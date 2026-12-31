using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Weapons;

/// <summary>
/// Works a gun that has a <see cref="WeaponMechanism"/>: each handling step takes hold of a part and moves it, and the springs and
/// links do the rest. <see cref="FirearmMechanics"/> is the same for a gun without one.
/// </summary>
public static class MechanismHandling
{
    /// <summary>Shares of a step: the hand is on the part, has it all the way back, and has let go or is back again.</summary>
    public const float Grab = 0.3f, Pulled = 0.6f, Away = 0.8f;

    public static void Initialize(ref FirearmComponent f, WeaponDefinitionPrototype def)
    {
        WeaponActions.ApplyTo(ref f, def);
        FirearmMechanics.Initialize(ref f);
        if (def.Mechanism is not { } m) return;
        f.Mechanism = MechanismSimulation.NewState(m, f, f.MagazineCapacity);
        ShowSelector(ref f, m);
        // Settle: the sears take hold.
        MechanismSimulation.Run(m, ref f, MechanismHand.None, m.TimeStep * 2f, new List<MechanismEvent>());
        MechanismSimulation.Read(m, ref f, f.Mechanism);
    }

    public static string? CannotStart(in FirearmComponent f, WeaponMechanism m, FirearmStep step) => step switch
    {
        FirearmStep.RackSlide or FirearmStep.PressCheck when m.Handle.Length == 0 => "no slide to pull",
        FirearmStep.SlideStop when !m.Links.Any(l => l.Kind == MechanismLinkKind.HoldOpen) => "no slide stop",
        FirearmStep.CockHammer when m.Hammer.Length == 0 => "the hammer is inside",
        FirearmStep.CockHammer when m.HasCylinder && !f.MagazineInserted => "the cylinder is open",
        FirearmStep.ToggleSafety when m.Selector.Count == 0 && !m.Parts.Any(p => p.SafetyLocks) => "no safety",
        FirearmStep.InsertMagazine when m.HasCylinder && f.MagazineInserted && !f.Busy => "open the cylinder first",
        _ => FirearmMechanics.CannotStart(f, step)
    };

    public static bool TryStart(ref FirearmComponent f, WeaponMechanism m, FirearmStep step)
    {
        if (CannotStart(f, m, step) is { } why)
        {
            f.Refused = $"{step}: {why}";
            return false;
        }
        return FirearmMechanics.TryStart(ref f, step);
    }

    /// <summary>Whether a hand can take a part along by itself: what is pulled, cocked, set or swung out. The rest goes by its links.</summary>
    public static bool CanTake(in FirearmComponent f, WeaponMechanism m, int part) =>
        part >= 0 && (part == m.IndexOf(m.Handle) || part == m.IndexOf(m.Hammer) || part == m.IndexOf(m.Magazine) || part == m.IndexOf(m.SelectorPart) ||
                      part == m.IndexOf(m.Ejector) && !f.MagazineInserted);

    /// <summary>A hand lets go of a part it took along to <paramref name="at"/> metres. Returns the handling step that comes to, if any.</summary>
    public static FirearmStep LetGo(ref FirearmComponent f, WeaponMechanism m, int part, float at)
    {
        if (f.Mechanism is not { } s || part < 0) return FirearmStep.None;
        if (part == m.IndexOf(m.SelectorPart))
        {
            // It clicks to the nearest place it has.
            float share = at / MathF.Max(1e-5f, m.Parts[part].Travel);
            int was = s.Selector;
            for (int i = 0; i < m.Selector.Count; i++)
                if (MathF.Abs(Place(m.Selector[i]) - share) < MathF.Abs(Place(m.Selector[s.Selector]) - share)) s.Selector = i;
            f.Safety = m.Selector[s.Selector] == AllowedFireModes.Safe;
            ShowSelector(ref f, m);
            return s.Selector == was ? FirearmStep.None : FirearmStep.ToggleSafety;
        }
        if (part == m.IndexOf(m.Handle)) return at > m.Parts[part].Travel * 0.5f ? FirearmStep.RackSlide : FirearmStep.None;
        if (part != m.IndexOf(m.Magazine)) return FirearmStep.None;
        bool taken = at > m.Parts[part].Travel * 0.5f;
        var step = taken == f.MagazineInserted ? taken ? FirearmStep.EjectMagazine : FirearmStep.InsertMagazine : FirearmStep.None;
        // The rounds stay in an open cylinder until the ejector is pushed.
        if (m.HasCylinder) f.MagazineInserted = !taken;
        else if (step != FirearmStep.None) FirearmMechanics.Complete(ref f, step);
        Settle(ref f, m);
        return step;
    }

    /// <summary>One frame: the hands' part in it, then the action. Returns the step that ended.</summary>
    public static FirearmStep Advance(ref FirearmComponent f, WeaponMechanism m, bool trigger, bool pull, float dt, List<MechanismEvent> events, HeldPartComponent? taken = null)
    {
        if (f.Mechanism is not { } s) return FirearmStep.None;
        if (f.CheckedTimeLeft > 0f) f.CheckedTimeLeft = MathF.Max(0f, f.CheckedTimeLeft - dt);
        if (pull) s.FingerLeft = m.ShortestPull;
        bool finger = f.Drawn && !f.Busy && (trigger || s.FingerLeft > 0f);
        s.FingerLeft = MathF.Max(0f, s.FingerLeft - dt);

        var step = f.Step;
        float was = f.StepProgress;
        var hand = new MechanismHand(finger, -1, 0f);
        if (f.Busy)
        {
            f.StepTime += dt;
            hand = Work(ref f, m, s, step, was, f.StepProgress);
        }
        else if (taken is { } held)
        {
            hand = new MechanismHand(finger, held.Part, held.At);
            if (held.Part == m.IndexOf(m.Ejector) && held.At > m.Parts[held.Part].Travel * 0.7f)
            {
                f.Feed?.Extract();
                Array.Fill(s.Chambers, ChamberState.Empty);
            }
        }
        MechanismSimulation.Run(m, ref f, hand, dt, events);
        if (step == FirearmStep.None || f.StepTime < f.StepLength) return FirearmStep.None;
        f.Step = FirearmStep.None;
        f.StepTime = f.StepLength = 0f;
        return step;
    }

    /// <summary>What the hand does at this point of a step, and what changes on the way.</summary>
    private static MechanismHand Work(ref FirearmComponent f, WeaponMechanism m, MechanismState s, FirearmStep step, float was, float now)
    {
        bool Passed(float at) => was < at && now >= at;
        float Travel(int part) => part >= 0 ? m.Parts[part].Travel : 0f;
        int handle = m.IndexOf(m.Handle), hammer = m.IndexOf(m.Hammer), magazine = m.IndexOf(m.Magazine), ejector = m.IndexOf(m.Ejector);
        switch (step)
        {
            case FirearmStep.RackSlide:
                return now >= Grab && now < Pulled + 0.05f ? new(false, handle, Travel(handle) * Ramp(now, Grab, Pulled)) : MechanismHand.None;

            case FirearmStep.PressCheck:
                if (Passed(Pulled))
                {
                    f.CheckedChamber = f.Chamber;
                    f.CheckedTimeLeft = 2.5f;
                }
                if (now < Grab || now >= Away + 0.1f) return MechanismHand.None;
                return new(false, handle, m.PressCheckTravel * (now < Pulled ? Ramp(now, Grab, Pulled) : 1f - Ramp(now, Pulled, Away)));

            case FirearmStep.CockHammer:
                return now >= Grab && now < Away ? new(false, hammer, Travel(hammer) * Ramp(now, Grab, Pulled)) : MechanismHand.None;

            case FirearmStep.SlideStop:
                if (Passed(Pulled))
                {
                    if (f.SlideLocked)
                    {
                        MechanismSimulation.HoldOpen(m, s, false);
                        return MechanismHand.None;
                    }
                    MechanismSimulation.HoldOpen(m, s, true);
                }
                return !f.SlideLocked && now >= Grab && now < Pulled ? new(false, handle, Travel(handle) * Ramp(now, Grab, Pulled - 0.05f)) : MechanismHand.None;

            case FirearmStep.ToggleSafety:
                if (!Passed(1f)) return MechanismHand.None;
                if (m.Selector.Count == 0) f.Safety = !f.Safety;
                else
                {
                    s.Selector = (s.Selector + 1) % m.Selector.Count;
                    f.Safety = m.Selector[s.Selector] == AllowedFireModes.Safe;
                    ShowSelector(ref f, m);
                }
                return MechanismHand.None;

            case FirearmStep.EjectMagazine when m.HasCylinder:
                Place(s, magazine, Travel(magazine) * Ramp(now, 0f, Grab));
                Place(s, ejector, Travel(ejector) * (Ramp(now, 0.4f, Pulled) - Ramp(now, Pulled, Away)));
                if (Passed(Pulled))
                {
                    f.Feed?.Extract();
                    Array.Fill(s.Chambers, ChamberState.Empty);
                    f.MagazineInserted = false;
                }
                return MechanismHand.None;

            case FirearmStep.InsertMagazine when m.HasCylinder:
                if (Passed(Pulled))
                {
                    FirearmMechanics.Complete(ref f, FirearmStep.InsertMagazine);
                    f.Feed?.Extract();
                    for (int i = 0; i < s.Chambers.Length; i++)
                    {
                        int slot = (s.AtHammer + i) % s.Chambers.Length;
                        s.Chambers[slot] = i < f.MagazineRounds ? ChamberState.Live : ChamberState.Empty;
                        if (i < f.MagazineRounds) f.Feed?.Load(slot);
                    }
                }
                Place(s, magazine, Travel(magazine) * (1f - Ramp(now, 0.75f, 1f)));
                return MechanismHand.None;

            case FirearmStep.EjectMagazine:
                Place(s, magazine, Travel(magazine) * Ramp(now, Grab, 1f));
                if (Passed(1f)) FirearmMechanics.Complete(ref f, FirearmStep.EjectMagazine);
                return MechanismHand.None;

            case FirearmStep.InsertMagazine:
                Place(s, magazine, Travel(magazine) * (1f - Ramp(now, Pulled, 0.95f)));
                if (Passed(1f)) FirearmMechanics.Complete(ref f, FirearmStep.InsertMagazine);
                return MechanismHand.None;
        }
        return MechanismHand.None;
    }

    /// <summary>Where the selector stands for a mode, as a share of its travel.</summary>
    private static float Place(AllowedFireModes mode) => mode switch { AllowedFireModes.Safe => 0f, AllowedFireModes.Semi => 0.5f, _ => 1f };

    private static void ShowSelector(ref FirearmComponent f, WeaponMechanism m)
    {
        if (f.Mechanism is not { } s || m.IndexOf(m.SelectorPart) is not (>= 0 and var part)) return;
        Place(s, part, Place(MechanismSimulation.Mode(m, f)) * m.Parts[part].Travel);
    }

    /// <summary>The weapon is put away in the middle of a step: the magazine is in or out, the cylinder open or shut.</summary>
    public static void Cancel(ref FirearmComponent f, WeaponMechanism m)
    {
        FirearmMechanics.Cancel(ref f);
        Settle(ref f, m);
    }

    /// <summary>Puts the magazine or the crane where it belongs with nobody's hand on it.</summary>
    public static void Settle(ref FirearmComponent f, WeaponMechanism m)
    {
        if (f.Mechanism is not { } s) return;
        int magazine = m.IndexOf(m.Magazine);
        if (magazine >= 0) Place(s, magazine, f.MagazineInserted ? 0f : m.Parts[magazine].Travel);
        Place(s, m.IndexOf(m.Ejector), 0f);
        s.FingerLeft = 0f;
        s.Still = false;
    }

    /// <summary>Whether the gun has no magazine to be seen: it is all the way out, and not on its way in a hand.</summary>
    public static bool MagazineAway(in FirearmComponent f, WeaponMechanism m) =>
        f.Mechanism is { } s && m.IndexOf(m.Magazine) is >= 0 and var i && s.X[i] >= m.Parts[i].Travel * 0.999f && !MagazineShown(f);

    /// <summary>Whether the magazine is to be seen: in the gun, or in the hand on its way.</summary>
    public static bool MagazineShown(in FirearmComponent f) =>
        f.MagazineInserted || f.Step == FirearmStep.InsertMagazine && (f.ByHand || f.StepProgress >= 0.5f);

    /// <summary>
    /// Where the off hand is in a step: between two sockets. A hand on a part goes with it, as the socket is on the part's bone.
    /// <see cref="WeaponSocketKind.Custom"/> is the pouch on the body, or where a magazine that is already in the hand waits.
    /// </summary>
    public static (WeaponSocketKind From, WeaponSocketKind To, float Blend) OffHand(in FirearmComponent f, WeaponMechanism m)
    {
        const WeaponSocketKind rest = WeaponSocketKind.SupportHand, pouch = WeaponSocketKind.Custom;
        float p = f.StepProgress;
        switch (f.Step)
        {
            case FirearmStep.RackSlide or FirearmStep.PressCheck:
            case FirearmStep.SlideStop when !f.SlideLocked:
                return p < Away ? (rest, WeaponSocketKind.ActionHandle, Ramp(p, 0f, Grab)) : (WeaponSocketKind.ActionHandle, rest, Ramp(p, Away, 1f));
            case FirearmStep.EjectMagazine when m.HasCylinder:
                return (rest, WeaponSocketKind.MagazineGrip, Ramp(p, 0f, Grab));
            case FirearmStep.EjectMagazine:
                return p < Pulled ? (rest, WeaponSocketKind.MagazineGrip, Ramp(p, 0f, Grab)) : (WeaponSocketKind.MagazineGrip, pouch, Ramp(p, 0.9f, 1f));
            case FirearmStep.InsertMagazine:
                if (p < Grab) return (f.ByHand ? pouch : rest, pouch, Ramp(p, 0f, Grab));
                return p < 0.95f ? (pouch, WeaponSocketKind.MagazineGrip, Ramp(p, Grab, 0.5f)) : (WeaponSocketKind.MagazineGrip, rest, Ramp(p, 0.95f, 1f));
        }
        return (rest, rest, 0f);
    }

    private static void Place(MechanismState s, int part, float x)
    {
        if (part < 0) return;
        s.X[part] = x;
        s.V[part] = 0f;
        s.Still = false;
    }

    private static float Ramp(float p, float from, float to)
    {
        float t = Math.Clamp((p - from) / MathF.Max(1e-4f, to - from), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
