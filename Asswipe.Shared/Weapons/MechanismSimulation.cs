using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Weapons;

/// <summary>
/// Moves the parts of a gun's action (<see cref="WeaponMechanism"/>) by their springs, by what they push on each other, by the
/// shot, and by the hands. What the gun does comes out of that: a hammer that gets home fast enough fires the round, a bolt that
/// goes back far enough throws the case out, and one that comes forward again brings the next round. Same inputs, same result, so
/// the server and a client that predicts agree.
/// </summary>
public static class MechanismSimulation
{
    private const float Home = 0.0005f;
    private const float MostHandSpeed = 6f;
    /// <summary>How far a hammer has to be ahead of the trigger's pawl for the pawl to have lost it (m).</summary>
    private const float Lost = 0.003f;

    public static MechanismState NewState(WeaponMechanism m, in FirearmComponent f, int capacity)
    {
        var s = new MechanismState { X = new float[m.Parts.Count], V = new float[m.Parts.Count] };
        if (m.HasCylinder)
        {
            s.Chambers = new ChamberState[Math.Max(1, capacity)];
            Array.Fill(s.Chambers, ChamberState.Live);
        }
        // A chambered gun starts with whatever its sear can hold drawn back.
        if (f.HammerCocked && !m.HasCylinder)
            foreach (var link in m.Links)
                if (link.Kind == MechanismLinkKind.Catch && m.IndexOf(link.Part) is var i and >= 0) s.X[i] = MathF.Max(s.X[i], link.At);
        return s;
    }

    public static AllowedFireModes Mode(WeaponMechanism m, in FirearmComponent f)
    {
        if (f.Safety) return AllowedFireModes.Safe;
        return m.Selector.Count == 0 || f.Mechanism == null ? AllowedFireModes.Semi : m.Selector[Math.Clamp(f.Mechanism.Selector, 0, m.Selector.Count - 1)];
    }

    /// <summary>Runs the action on by <paramref name="dt"/> seconds and adds what happened to <paramref name="events"/>.</summary>
    public static void Run(WeaponMechanism m, ref FirearmComponent f, in MechanismHand hand, float dt, List<MechanismEvent> events)
    {
        if (f.Mechanism is not { } s || s.X.Length != m.Parts.Count) return;
        int trigger = m.IndexOf(m.Trigger);
        bool idle = !hand.Finger && hand.Part < 0 && (trigger < 0 || s.X[trigger] <= 0f);
        if (s.Still && idle) return;

        float step = Math.Clamp(m.TimeStep, 0.00005f, 0.002f);
        s.Left += MathF.Min(dt, 0.1f);
        var mode = Mode(m, f);
        // The hand gets where it is going by the end of the frame, at an even speed: a jerk would throw the part ahead of it.
        float pace = hand.Part >= 0 ? MathF.Min(MostHandSpeed, MathF.Abs(hand.Target - s.X[hand.Part]) / MathF.Max(step, dt)) : 0f;
        bool moved = false;
        while (s.Left >= step)
        {
            s.Left -= step;
            moved |= Step(m, ref f, s, hand, pace, trigger, mode, step, events);
        }
        s.Still = idle && !moved && s.SinceShot < 0f;
        Read(m, ref f, s);
    }

    private static bool Step(WeaponMechanism m, ref FirearmComponent f, MechanismState s, in MechanismHand hand, float pace, int trigger, AllowedFireModes mode,
        float dt, List<MechanismEvent> events)
    {
        int n = m.Parts.Count;
        Span<float> before = stackalloc float[n], low = stackalloc float[n], force = stackalloc float[n];
        s.X.CopyTo(before);
        low.Clear();
        force.Clear();
        bool safe = mode == AllowedFireModes.Safe;
        bool Fixed(int i, in MechanismHand h) => i == trigger || i == h.Part || safe && m.Parts[i].SafetyLocks || i == m.IndexOf(m.Cylinder);

        if (s.SinceShot >= 0f) s.SinceShot += dt;
        bool gas = false;

        // What holds and what drives, from where everything is now.
        for (int l = 0; l < m.Links.Count; l++)
        {
            var link = m.Links[l];
            uint bit = 1u << l;
            int part = m.IndexOf(link.Part), by = m.IndexOf(link.By);
            if (part < 0) continue;
            switch (link.Kind)
            {
                case MechanismLinkKind.Catch:
                    int cut = m.IndexOf(link.Cut);
                    if (cut >= 0 && mode != AllowedFireModes.Auto && s.X[cut] > link.CutAt) s.Off |= bit;
                    if (by >= 0 && (s.X[by] < link.Release * 0.5f || link.Below)) s.Off &= ~bit;
                    bool open = link.Modes != AllowedFireModes.None && (link.Modes & mode) == 0 ||
                                by >= 0 && (s.Off & bit) == 0 && link.Below == s.X[by] < link.Release && IsHome(m, s, link.Needs);
                    if (open) s.Holding &= ~bit;
                    else if (s.X[part] >= link.At - 1e-6f) s.Holding |= bit;
                    if ((s.Holding & bit) != 0) low[part] = MathF.Max(low[part], link.At);
                    break;
                case MechanismLinkKind.HoldOpen:
                    bool empty = f.MagazineInserted && f.MagazineRounds <= 0;
                    if (empty && s.X[part] >= link.At) s.Holding |= bit;
                    else if (!empty && hand.Part >= 0 && s.X[part] > link.At + Home) s.Holding &= ~bit;
                    if ((s.Holding & bit) != 0) low[part] = MathF.Max(low[part], link.At);
                    break;
                case MechanismLinkKind.Drive when s.SinceShot >= 0f:
                    if (s.SinceShot < link.Delay + link.Seconds)
                    {
                        gas = true;
                        if (s.SinceShot >= link.Delay) force[part] += link.Impulse / MathF.Max(dt, link.Seconds);
                    }
                    break;
            }
        }
        if (!gas) s.SinceShot = -1f;

        // Springs, and the hands.
        for (int i = 0; i < n; i++)
        {
            var part = m.Parts[i];
            if (i == trigger || i == hand.Part)
            {
                if (safe && part.SafetyLocks) { s.V[i] = 0f; continue; }
                float to = i == hand.Part ? Math.Clamp(hand.Target, 0f, part.Travel) : hand.Finger ? part.Travel : 0f;
                float most = i == hand.Part ? pace * dt : m.FingerSpeed * dt;
                float next = s.X[i] + Math.Clamp(to - s.X[i], -most, most);
                s.V[i] = (next - s.X[i]) / dt;
                s.X[i] = next;
                continue;
            }
            if (Fixed(i, hand)) { s.V[i] = 0f; continue; }
            float mass = MathF.Max(1e-4f, part.Mass);
            float push = force[i] - (part.Spring > 0f || part.Preload > 0f ? part.Spring * s.X[i] + part.Preload : 0f) - part.Damping * s.V[i];
            s.V[i] += push / mass * dt;
            s.X[i] += s.V[i] * dt;
        }

        // What shoves what.
        for (int l = 0; l < m.Links.Count; l++)
        {
            var link = m.Links[l];
            if (link.Kind != MechanismLinkKind.Push) continue;
            int a = m.IndexOf(link.Part), b = m.IndexOf(link.By);
            if (a < 0 || b < 0) continue;
            uint bit = 1u << l;
            float to = MathF.Min((s.X[a] - link.At) * link.Ratio, m.Parts[b].Travel);
            if (link.Release > 0f)
            {
                if (s.X[a] <= link.At + Home) s.Off &= ~bit;
                else if (s.X[a] >= link.Release || s.X[b] > to + Lost) s.Off |= bit;
                if ((s.Off & bit) != 0) continue;
            }
            if (s.X[a] <= link.At || s.X[b] >= to) continue;
            if (to >= m.Parts[b].Travel)
            {
                // It is all the way back and out of the way: held there, and no drag on what goes past.
                s.X[b] = to;
                s.V[b] = 0f;
                continue;
            }
            float wa = Fixed(a, hand) ? 0f : 1f / MathF.Max(1e-4f, m.Parts[a].Mass), wb = Fixed(b, hand) ? 0f : 1f / MathF.Max(1e-4f, m.Parts[b].Mass);
            float share = wa * link.Ratio * link.Ratio + wb;
            if (share <= 0f) continue;
            float gap = (to - s.X[b]) / share;
            s.X[a] -= wa * link.Ratio * gap;
            s.X[b] += wb * gap;
            float closing = link.Ratio * s.V[a] - s.V[b];
            if (closing <= 0f) continue;
            closing /= share;
            s.V[a] -= wa * link.Ratio * closing;
            s.V[b] += wb * closing;
        }

        // The ends of their travel, and what gets there. A part that fires has arrived with this speed.
        bool moved = false;
        for (int i = 0; i < n; i++)
        {
            if (i == m.IndexOf(m.Cylinder)) continue;
            var part = m.Parts[i];
            float arrived = -s.V[i];
            if (s.X[i] <= low[i])
            {
                s.X[i] = low[i];
                if (s.V[i] < 0f) s.V[i] = -s.V[i] * part.Bounce;
                if (MathF.Abs(s.V[i]) < 0.02f) s.V[i] = 0f;
                if (low[i] <= 0f && before[i] > 0f) Arrive(m, ref f, s, i, arrived, events);
            }
            else if (s.X[i] >= part.Travel)
            {
                s.X[i] = part.Travel;
                if (s.V[i] > 0f) s.V[i] = -s.V[i] * part.Bounce;
            }
            moved |= MathF.Abs(s.X[i] - before[i]) > 1e-7f;
        }

        for (int l = 0; l < m.Links.Count; l++)
        {
            var link = m.Links[l];
            int part = m.IndexOf(link.Part);
            if (part < 0) continue;
            switch (link.Kind)
            {
                case MechanismLinkKind.Eject when before[part] < link.At && s.X[part] >= link.At && f.Chamber != ChamberState.Empty:
                    if (f.Chamber == ChamberState.Live) f.RoundsEjected++;
                    events.Add(f.Chamber == ChamberState.Live ? MechanismEvent.RoundOut : MechanismEvent.CaseOut);
                    f.Chamber = ChamberState.Empty;
                    break;
                case MechanismLinkKind.Feed when before[part] > link.At && s.X[part] <= link.At && f.Chamber == ChamberState.Empty &&
                                                 f.MagazineInserted && f.MagazineRounds > 0:
                    f.MagazineRounds--;
                    f.Chamber = ChamberState.Live;
                    events.Add(MechanismEvent.Fed);
                    break;
                case MechanismLinkKind.Index:
                    Turn(m, s, link, 1u << l, part);
                    break;
            }
        }
        return moved;
    }

    private static void Arrive(WeaponMechanism m, ref FirearmComponent f, MechanismState s, int part, float speed, List<MechanismEvent> events)
    {
        foreach (var link in m.Links)
        {
            if (link.Kind != MechanismLinkKind.Strike || m.IndexOf(link.Part) != part || speed < link.Speed || !IsHome(m, s, link.Needs)) continue;
            bool cylinder = s.Chambers.Length > 0;
            if ((cylinder ? s.Chambers[s.AtHammer] : f.Chamber) != ChamberState.Live)
            {
                f.DryFires++;
                events.Add(MechanismEvent.Click);
                continue;
            }
            if (cylinder) s.Chambers[s.AtHammer] = ChamberState.Spent;
            f.Chamber = ChamberState.Spent;
            f.ShotsFired++;
            s.SinceShot = 0f;
            events.Add(MechanismEvent.Fired);
        }
    }

    private static void Turn(WeaponMechanism m, MechanismState s, MechanismLink link, uint ready, int cylinder)
    {
        int by = m.IndexOf(link.By);
        if (by < 0 || s.Chambers.Length == 0) return;
        if (s.X[by] <= link.At) s.Ready |= ready;
        float turned = (s.Ready & ready) != 0 ? Math.Clamp((s.X[by] - link.At) / MathF.Max(1e-5f, link.Release - link.At), 0f, 1f) : 0f;
        if (turned >= 1f)
        {
            s.Ready &= ~ready;
            s.AtHammer = (s.AtHammer + 1) % s.Chambers.Length;
            turned = 0f;
        }
        s.X[cylinder] = (s.AtHammer + turned) * m.Parts[cylinder].Travel;
    }

    public static bool IsHome(WeaponMechanism m, MechanismState s, string part) => m.IndexOf(part) is var i && (i < 0 || s.X[i] <= Home);

    /// <summary>Lets go of whatever holds the action open (the slide stop, the bolt catch), or sets it.</summary>
    public static void HoldOpen(WeaponMechanism m, MechanismState s, bool hold)
    {
        for (int l = 0; l < m.Links.Count; l++)
            if (m.Links[l].Kind == MechanismLinkKind.HoldOpen) s.Holding = hold ? s.Holding | 1u << l : s.Holding & ~(1u << l);
        s.Still = false;
    }

    /// <summary>The plain state everything else reads (the HUD, the network), from where the parts are.</summary>
    public static void Read(WeaponMechanism m, ref FirearmComponent f, MechanismState s)
    {
        f.SlideLocked = false;
        int hammer = m.IndexOf(m.Hammer);
        bool cocked = false;
        for (int l = 0; l < m.Links.Count; l++)
        {
            if ((s.Holding & 1u << l) == 0) continue;
            if (m.Links[l].Kind == MechanismLinkKind.HoldOpen) f.SlideLocked = true;
            if (m.Links[l].Kind == MechanismLinkKind.Catch && (hammer < 0 || m.IndexOf(m.Links[l].Part) == hammer)) cocked = true;
        }
        f.HammerCocked = cocked;
        if (s.Chambers.Length == 0) return;
        f.Chamber = s.Chambers[s.AtHammer];
        f.MagazineRounds = s.Chambers.Count(c => c == ChamberState.Live) - (f.Chamber == ChamberState.Live ? 1 : 0);
    }
}
