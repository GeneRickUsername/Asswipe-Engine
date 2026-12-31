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
        var s = new MechanismState
        {
            X = new float[m.Parts.Count],
            V = new float[m.Parts.Count],
            Y = new float[m.Parts.Count],
            Vy = new float[m.Parts.Count]
        };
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
        if (s.Y.Length != n) { s.Y = new float[n]; s.Vy = new float[n]; }
        s.Overconstrained = false;
        s.OverconstrainedPart = -1;
        s.OverconstraintResidual = 0f;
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
                    bool disconnected = cut >= 0 && mode != AllowedFireModes.Auto && s.X[cut] > link.CutAt;
                    if (disconnected) s.Off |= bit;
                    else if (by >= 0 && (s.X[by] < link.Release * 0.5f || link.Below))
                    {
                        if ((s.Off & bit) != 0 && by == trigger && before[by] > 1e-5f) events.Add(MechanismEvent.TriggerReset);
                        s.Off &= ~bit;
                    }
                    bool open = link.Modes != AllowedFireModes.None && (link.Modes & mode) == 0 ||
                                by >= 0 && (s.Off & bit) == 0 && link.Below == s.X[by] < link.Release && IsHome(m, s, link.Needs);
                    if (open) s.Holding &= ~bit;
                    else if (s.X[part] >= link.At - 1e-6f)
                    {
                        if ((s.Holding & bit) == 0 && part == m.IndexOf(m.Hammer)) events.Add(MechanismEvent.HammerCocked);
                        s.Holding |= bit;
                    }
                    if ((s.Holding & bit) != 0) low[part] = MathF.Max(low[part], link.At);
                    break;
                case MechanismLinkKind.HoldOpen:
                    bool empty = f.MagazineInserted && f.MagazineRounds <= 0;
                    if (empty && s.X[part] >= link.At)
                    {
                        if ((s.Holding & bit) == 0) events.Add(MechanismEvent.BoltLocked);
                        s.Holding |= bit;
                    }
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

        // Active malfunction physically wedges the bolt/slide at s.JamAt until cleared via Receiver 2 procedure.
        int jamBolt = m.IndexOf(m.Bolt);
        if (jamBolt < 0) jamBolt = m.IndexOf(m.Handle);
        if (s.Jam != JamKind.None && jamBolt >= 0)
        {
            low[jamBolt] = MathF.Max(low[jamBolt], s.JamAt);
            // Clearing: racking manually past JamAt + 12mm clears Stovepipe/FailureToFeed; DoubleFeed requires mag out first!
            bool handRacking = hand.Part >= 0 && s.X[jamBolt] >= MathF.Min(m.Parts[jamBolt].Travel - 0.001f, s.JamAt + 0.012f);
            if (handRacking && (s.Jam != JamKind.DoubleFeed || !f.MagazineInserted))
            {
                s.Jam = JamKind.None;
                s.JamAt = 0f;
                if (f.Chamber != ChamberState.Empty)
                {
                    f.Feed?.Extract();
                    f.Chamber = ChamberState.Empty;
                }
                low[jamBolt] = 0f;
                events.Add(MechanismEvent.JamCleared);
            }
        }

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
            // Fouling adds slight mechanical drag to reciprocating parts.
            float effectiveDamping = part.Damping * (1f + s.Fouling * 0.65f);
            float push = force[i] - (part.Spring > 0f || part.Preload > 0f ? part.Spring * s.X[i] + part.Preload : 0f) - effectiveDamping * s.V[i];
            s.V[i] += push / mass * dt;
            s.X[i] += s.V[i] * dt;

            // Optional 2nd clearance axis (Y) return spring so parts slide back once no longer shifted out of the way.
            if (part.TravelY > 0f)
            {
                float fy = -(part.SpringY > 0f ? part.SpringY : 200f) * s.Y[i] - (effectiveDamping + 2.5f) * s.Vy[i];
                s.Vy[i] += fy / mass * dt;
                s.Y[i] = Math.Clamp(s.Y[i] + s.Vy[i] * dt, 0f, part.TravelY);
            }
        }

        // Iterative Gauss-Seidel constraint solver (4 passes) supporting multiple relations per part:
        // Push (one-way shove), Pull (bidirectional grab-and-pull), and ShiftY (2D slide-out-of-the-way).
        const int SolverPasses = 4;
        for (int pass = 0; pass < SolverPasses; pass++)
        {
            for (int l = 0; l < m.Links.Count; l++)
            {
                var link = m.Links[l];
                if (link.Kind is not (MechanismLinkKind.Push or MechanismLinkKind.Pull or MechanismLinkKind.ShiftY)) continue;
                int a = m.IndexOf(link.Part), b = m.IndexOf(link.By);
                if (a < 0 || b < 0) continue;
                // 2D clearance check: if either part has slid out of the way on Y, this relation disengages!
                if (link.ClearY > 0f && (s.Y[a] >= link.ClearY || s.Y[b] >= link.ClearY)) continue;

                uint bit = 1u << l;
                if (link.Kind == MechanismLinkKind.ShiftY)
                {
                    if (m.Parts[b].TravelY <= 0f) continue;
                    float targetY = Math.Clamp((s.X[a] - link.At) * link.Ratio, 0f, m.Parts[b].TravelY);
                    if (s.X[a] > link.At && s.Y[b] < targetY)
                    {
                        s.Y[b] = targetY;
                        s.Vy[b] = 0f;
                    }
                    continue;
                }

                float to = Math.Clamp((s.X[a] - link.At) * link.Ratio, 0f, m.Parts[b].Travel);
                if (link.Release > 0f)
                {
                    if (s.X[a] <= link.At + Home) s.Off &= ~bit;
                    else if (s.X[a] >= link.Release || (link.Kind == MechanismLinkKind.Push && s.X[b] > to + Lost)) s.Off |= bit;
                    if ((s.Off & bit) != 0) continue;
                }

                if (link.Kind == MechanismLinkKind.Push)
                {
                    if (s.X[a] <= link.At || s.X[b] >= to) continue;
                    if (to >= m.Parts[b].Travel)
                    {
                        s.X[b] = to;
                        s.V[b] = 0f;
                        continue;
                    }
                }
                else // MechanismLinkKind.Pull (grab & pull along with Part A once past At)
                {
                    if (s.X[a] < link.At) continue;
                    if (MathF.Abs(to - s.X[b]) <= 1e-6f) continue;
                }

                float wa = Fixed(a, hand) ? 0f : 1f / MathF.Max(1e-4f, m.Parts[a].Mass);
                float wb = Fixed(b, hand) ? 0f : 1f / MathF.Max(1e-4f, m.Parts[b].Mass);
                float share = wa * link.Ratio * link.Ratio + wb;
                if (share <= 0f) continue;
                float gap = (to - s.X[b]) / share;
                s.X[a] = Math.Clamp(s.X[a] - wa * link.Ratio * gap, 0f, m.Parts[a].Travel);
                s.X[b] = Math.Clamp(s.X[b] + wb * gap, 0f, m.Parts[b].Travel);

                float closing = link.Ratio * s.V[a] - s.V[b];
                if (link.Kind == MechanismLinkKind.Push && closing <= 0f) continue;
                closing /= share;
                s.V[a] -= wa * link.Ratio * closing;
                s.V[b] += wb * closing;
            }
        }

        // Overconstraint / bind check: measure any remaining unresolvable conflict across active Push/Pull relations.
        float maxRes = 0f;
        int bindPart = -1;
        for (int l = 0; l < m.Links.Count; l++)
        {
            var link = m.Links[l];
            if (link.Kind is not (MechanismLinkKind.Push or MechanismLinkKind.Pull)) continue;
            int a = m.IndexOf(link.Part), b = m.IndexOf(link.By);
            if (a < 0 || b < 0) continue;
            if (link.ClearY > 0f && (s.Y[a] >= link.ClearY || s.Y[b] >= link.ClearY)) continue;
            if (link.Release > 0f && (s.Off & (1u << l)) != 0) continue;
            if (s.X[a] <= link.At) continue;
            float to = Math.Clamp((s.X[a] - link.At) * link.Ratio, 0f, m.Parts[b].Travel);
            float res = link.Kind == MechanismLinkKind.Push ? MathF.Max(0f, to - s.X[b]) : MathF.Abs(to - s.X[b]);
            if (res > maxRes) { maxRes = res; bindPart = b; }
        }
        if (maxRes > 0.0015f)
        {
            s.Overconstrained = true;
            s.OverconstrainedPart = bindPart;
            s.OverconstraintResidual = maxRes;
            if (bindPart >= 0 && bindPart < n) s.V[bindPart] *= 0.25f;
        }

        // The ends of their travel, and what gets there. A part that fires has arrived with this speed.
        int boltIdx = m.IndexOf(m.Bolt);
        if (boltIdx < 0) boltIdx = m.IndexOf(m.Handle);
        const float StopHysteresis = 0.003f;
        bool moved = false;
        for (int i = 0; i < n; i++)
        {
            if (i == m.IndexOf(m.Cylinder)) continue;
            var part = m.Parts[i];
            uint stopBit = i < 32 ? (1u << i) : 0u;
            float arrived = -s.V[i];
            float rearSpeed = s.V[i];
            if (stopBit != 0u)
            {
                if (s.X[i] > StopHysteresis) s.FrontStopArmed |= stopBit;
                if (s.X[i] < part.Travel - StopHysteresis) s.RearStopArmed |= stopBit;
            }
            if (s.X[i] <= low[i])
            {
                s.X[i] = low[i];
                if (s.V[i] < 0f) s.V[i] = -s.V[i] * part.Bounce;
                if (MathF.Abs(s.V[i]) < 0.02f) s.V[i] = 0f;
                if (low[i] <= 0f && before[i] > 0f)
                {
                    if (i == boltIdx && arrived > 0.55f && hand.Part < 0 && (stopBit == 0u || (s.FrontStopArmed & stopBit) != 0u))
                    {
                        s.FrontStopArmed &= ~stopBit;
                        s.LastImpactSpeed = arrived;
                        s.LastImpactMass = part.Mass;
                        events.Add(MechanismEvent.BoltClosed);
                    }
                    Arrive(m, ref f, s, i, arrived, events);
                }
            }
            else if (s.X[i] >= part.Travel)
            {
                s.X[i] = part.Travel;
                if (i == boltIdx && before[i] < part.Travel && rearSpeed > 0.65f && hand.Part < 0 && (stopBit == 0u || (s.RearStopArmed & stopBit) != 0u))
                {
                    s.RearStopArmed &= ~stopBit;
                    s.LastImpactSpeed = rearSpeed;
                    s.LastImpactMass = part.Mass;
                    events.Add(MechanismEvent.BoltBack);
                }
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
                    // During automatic cycling (hand not racking), a weak/short-stroked bolt can stovepipe a spent case.
                    if (hand.Part < 0 && f.Chamber == ChamberState.Spent && s.V[part] < m.MinEjectSpeed && s.Jam == JamKind.None)
                    {
                        s.Jam = JamKind.Stovepipe;
                        s.JamAt = link.At;
                        events.Add(MechanismEvent.Jammed);
                        break;
                    }
                    if (f.Chamber == ChamberState.Live) f.RoundsEjected++;
                    events.Add(f.Chamber == ChamberState.Live ? MechanismEvent.RoundOut : MechanismEvent.CaseOut);
                    f.Feed?.Extract();
                    f.Chamber = ChamberState.Empty;
                    break;
                case MechanismLinkKind.Feed when before[part] > link.At && s.X[part] <= link.At &&
                                                 f.MagazineInserted && f.MagazineRounds > 0 && s.Jam == JamKind.None:
                    if (f.Chamber != ChamberState.Empty)
                    {
                        // Chamber still occupied while stripping a new round -> Double Feed!
                        s.Jam = JamKind.DoubleFeed;
                        s.JamAt = link.At;
                        events.Add(MechanismEvent.Jammed);
                        break;
                    }
                    f.Feed?.Load();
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
        int trigger = m.IndexOf(m.Trigger);
        foreach (var link in m.Links)
        {
            if (link.Kind != MechanismLinkKind.Strike || m.IndexOf(link.Part) != part || speed < link.Speed || !IsHome(m, s, link.Needs)) continue;
            // Firing-pin block (drop safety): blocks primer strike unless the trigger is pulled past halfway.
            if (m.DropSafe && trigger >= 0 && s.X[trigger] < m.Parts[trigger].Travel * 0.5f) continue;
            bool cylinder = s.Chambers.Length > 0;
            if ((cylinder ? s.Chambers[s.AtHammer] : f.Chamber) != ChamberState.Live)
            {
                f.DryFires++;
                events.Add(MechanismEvent.Click);
                continue;
            }
            f.Feed?.Strike(cylinder ? s.AtHammer : 0);
            if (cylinder) s.Chambers[s.AtHammer] = ChamberState.Spent;
            f.Chamber = ChamberState.Spent;
            f.ShotsFired++;
            s.Fouling = MathF.Min(1f, s.Fouling + 0.002f);
            s.SinceShot = 0f;
            events.Add(MechanismEvent.Fired);

            // Multi-Barrel IndexSplitter: Rotary/Alternating advance active barrel; Volley fires extra barrels simultaneously.
            if (m.BarrelCount > 1)
            {
                if (m.BarrelMode == MultiBarrelMode.Volley)
                {
                    int extra = Math.Min(m.BarrelCount - 1, f.MagazineRounds);
                    for (int b = 0; b < extra; b++)
                    {
                        f.MagazineRounds--;
                        f.ShotsFired++;
                        s.ActiveBarrel = (s.ActiveBarrel + 1) % m.BarrelCount;
                        events.Add(MechanismEvent.Fired);
                    }
                }
                else
                {
                    s.ActiveBarrel = (s.ActiveBarrel + 1) % m.BarrelCount;
                }
            }
        }
    }

    /// <summary>Physically induces a Receiver 2 malfunction at the appropriate bolt/slide travel position.</summary>
    public static void InduceJam(WeaponMechanism m, ref FirearmComponent f, MechanismState s, JamKind kind)
    {
        if (kind == JamKind.None) { s.Jam = JamKind.None; s.JamAt = 0f; f.Jam = JamKind.None; return; }
        int bolt = m.IndexOf(m.Bolt);
        if (bolt < 0) bolt = m.IndexOf(m.Handle);
        if (bolt < 0) return;
        float at = m.Parts[bolt].Travel * 0.55f;
        foreach (var l in m.Links)
        {
            if (kind == JamKind.Stovepipe && l.Kind == MechanismLinkKind.Eject) { at = l.At; break; }
            if (kind is JamKind.FailureToFeed or JamKind.DoubleFeed && l.Kind == MechanismLinkKind.Feed) { at = l.At; break; }
        }
        s.Jam = kind;
        s.JamAt = at;
        s.X[bolt] = MathF.Max(s.X[bolt], at);
        s.V[bolt] = 0f;
        s.Still = false;
        f.Jam = kind;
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
        f.Jam = s.Jam;
        if (s.Chambers.Length == 0) return;
        f.Chamber = s.Chambers[s.AtHammer];
        f.MagazineRounds = s.Chambers.Count(c => c == ChamberState.Live) - (f.Chamber == ChamberState.Live ? 1 : 0);
    }
}
