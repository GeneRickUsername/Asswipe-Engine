using Asswipe.Shared.Components.Weapons;

namespace Asswipe.Shared.Weapons;

/// <summary>
/// The rules of a single-action, magazine-fed semi-automatic pistol, as pure functions of <see cref="FirearmComponent"/>.
/// FirearmSystem calls these on the server and, for prediction, on the owning client; both reach the same state from the
/// same inputs because nothing here reads anything but the component.
/// </summary>
public static class FirearmMechanics
{
    /// <summary>Spawn state: a full magazine in the well, full spares in the pouch, chamber per StartChambered.</summary>
    public static void Initialize(ref FirearmComponent f)
    {
        f.Pouch = new List<int>();
        for (int i = 0; i < f.SpareMagazines; i++) f.Pouch.Add(f.MagazineCapacity);
        f.MagazineInserted = true;
        f.MagazineRounds = f.MagazineCapacity;
        f.Chamber = ChamberState.Empty;
        f.HammerCocked = false;
        if (f.StartChambered)
        {
            f.MagazineRounds--;
            f.Chamber = ChamberState.Live;
            f.HammerCocked = true;
        }
        f.SlideLocked = false;
        f.Safety = false;
        f.Step = FirearmStep.None;
        f.StepTime = f.StepLength = 0f;
        f.Refused = string.Empty;
        f.Initialized = true;
    }

    public static float Duration(in FirearmComponent f, FirearmStep step) => step switch
    {
        FirearmStep.EjectMagazine => f.EjectTime,
        FirearmStep.InsertMagazine => f.InsertTime,
        FirearmStep.RackSlide => f.RackTime,
        FirearmStep.SlideStop => f.SlideStopTime,
        FirearmStep.ToggleSafety => f.SafetyTime,
        FirearmStep.PressCheck => f.PressCheckTime,
        FirearmStep.CockHammer => f.CockTime,
        _ => 0f
    };

    /// <summary>Why <paramref name="step"/> can't start now, or null when it can.</summary>
    public static string? CannotStart(in FirearmComponent f, FirearmStep step)
    {
        if (!f.Drawn) return "not drawn";
        if (f.Busy) return "busy";
        return step switch
        {
            FirearmStep.EjectMagazine when !f.MagazineInserted => "no magazine in the gun",
            FirearmStep.InsertMagazine when f.MagazineInserted => "a magazine is already in",
            FirearmStep.InsertMagazine when !f.ByHand && (f.Pouch?.Count ?? 0) == 0 => "no magazines in the pouch",
            FirearmStep.RackSlide when f.Safety => "safety is on",
            FirearmStep.SlideStop when f.Safety => "safety is on",
            FirearmStep.PressCheck when f.SlideLocked => "slide is open",
            FirearmStep.CockHammer when f.HammerCocked => "hammer already cocked",
            FirearmStep.CockHammer when f.SlideLocked => "slide is open",
            FirearmStep.None => "no step",
            _ => null
        };
    }

    /// <summary>Starts a step if it is allowed; records the refusal otherwise.</summary>
    public static bool TryStart(ref FirearmComponent f, FirearmStep step)
    {
        if (CannotStart(f, step) is { } why)
        {
            f.Refused = $"{step}: {why}";
            return false;
        }
        f.Refused = string.Empty;
        f.Step = step;
        f.StepTime = 0f;
        f.StepLength = MathF.Max(0f, Duration(f, step));
        return true;
    }

    /// <summary>Advances the current step; applies its effect when it completes. Returns the step that completed.</summary>
    public static FirearmStep Advance(ref FirearmComponent f, float dt)
    {
        if (f.CheckedTimeLeft > 0f) f.CheckedTimeLeft = MathF.Max(0f, f.CheckedTimeLeft - dt);
        if (f.CycleLeft > 0f) f.CycleLeft = MathF.Max(0f, f.CycleLeft - dt);
        if (!f.Busy) return FirearmStep.None;
        f.StepTime += dt;
        if (f.StepTime < f.StepLength) return FirearmStep.None;
        var done = f.Step;
        f.Step = FirearmStep.None;
        f.StepTime = f.StepLength = 0f;
        Complete(ref f, done);
        return done;
    }

    /// <summary>Drops the current step without its effect (weapon put away).</summary>
    public static void Cancel(ref FirearmComponent f)
    {
        f.Step = FirearmStep.None;
        f.StepTime = f.StepLength = 0f;
    }

    public static void Complete(ref FirearmComponent f, FirearmStep step)
    {
        switch (step)
        {
            case FirearmStep.EjectMagazine:
                if (!f.MagazineInserted) break;
                f.Feed?.Remove(f.ByHand);
                if (f.ByHand) f.HandRounds = f.MagazineRounds;
                else (f.Pouch ??= new List<int>()).Add(f.MagazineRounds);
                f.MagazineInserted = false;
                f.MagazineRounds = 0;
                break;

            case FirearmStep.InsertMagazine:
                if (f.ByHand && !f.MagazineInserted)
                {
                    f.Feed?.Insert(-1);
                    f.MagazineRounds = Math.Min(f.HandRounds, f.MagazineCapacity);
                    f.MagazineInserted = true;
                    break;
                }
                if (f.MagazineInserted || f.Pouch == null || f.Pouch.Count == 0) break;
                int best = 0;
                for (int i = 1; i < f.Pouch.Count; i++) if (f.Pouch[i] > f.Pouch[best]) best = i;
                f.Feed?.Insert(best);
                f.MagazineRounds = f.Pouch[best];
                f.Pouch.RemoveAt(best);
                f.MagazineInserted = true;
                break;

            case FirearmStep.RackSlide:
                // Back: extract and throw out whatever is chambered, cock the hammer. Forward: strip the next round.
                OpenSlide(ref f);
                CloseSlide(ref f, lockOnEmpty: true);
                break;

            case FirearmStep.SlideStop:
                if (f.SlideLocked)
                {
                    f.SlideLocked = false;
                    Feed(ref f);
                }
                else
                {
                    OpenSlide(ref f);
                    f.SlideLocked = true;
                }
                break;

            case FirearmStep.ToggleSafety:
                f.Safety = !f.Safety;
                break;

            case FirearmStep.PressCheck:
                f.CheckedChamber = f.Chamber;
                f.CheckedTimeLeft = 2.5f;
                break;

            case FirearmStep.CockHammer:
                if (!f.SlideLocked) f.HammerCocked = true;
                break;
        }
    }

    /// <summary>
    /// A trigger press. A shot needs the action done cycling from the last one, the slide closed, the safety off, the hammer cocked and no step
    /// in progress. The hammer falls on whatever is chambered: a live round fires and the action cycles (spent case out,
    /// hammer cocked, next round fed, or the slide locks open on an empty magazine); anything else just clicks.
    /// </summary>
    public static TriggerResult PullTrigger(ref FirearmComponent f)
    {
        if (!f.Drawn || f.Busy || f.CycleLeft > 0f || f.Safety || f.SlideLocked || !f.HammerCocked) return TriggerResult.Blocked;

        f.HammerCocked = false;
        if (f.Chamber != ChamberState.Live)
        {
            f.DryFires++;
            return TriggerResult.Click;
        }

        f.Feed?.Strike(0);
        f.Feed?.Extract();
        f.Chamber = ChamberState.Spent;
        f.ShotsFired++;
        f.CycleLeft = f.CycleTime;
        // Recoil drives the slide back: the spent case is extracted and the hammer recocked...
        f.Chamber = ChamberState.Empty;
        f.HammerCocked = true;
        // ...and the recoil spring returns it, feeding from the magazine; an empty magazine's follower locks it open.
        CloseSlide(ref f, lockOnEmpty: true);
        return TriggerResult.Fired;
    }

    private static void OpenSlide(ref FirearmComponent f)
    {
        f.Feed?.Extract();
        if (f.Chamber == ChamberState.Live) f.RoundsEjected++;
        f.Chamber = ChamberState.Empty;
        f.HammerCocked = true;
    }

    /// <summary>Slide runs forward; with an inserted but empty magazine the follower catches the slide stop.</summary>
    private static void CloseSlide(ref FirearmComponent f, bool lockOnEmpty)
    {
        if (lockOnEmpty && f.MagazineInserted && f.MagazineRounds <= 0)
        {
            f.SlideLocked = true;
            return;
        }
        f.SlideLocked = false;
        Feed(ref f);
    }

    private static void Feed(ref FirearmComponent f)
    {
        if (f.Chamber != ChamberState.Empty || !f.MagazineInserted || f.MagazineRounds <= 0) return;
        f.Feed?.Load();
        f.MagazineRounds--;
        f.Chamber = ChamberState.Live;
    }

    /// <summary>One-line state for the HUD and console.</summary>
    public static string Describe(in FirearmComponent f)
    {
        string mag = f.MagazineInserted ? $"{f.MagazineRounds}/{f.MagazineCapacity}" : "none";
        string pouch = f.Pouch == null || f.Pouch.Count == 0 ? "empty" : string.Join(" ", f.Pouch);
        string step = f.Busy ? $" | {f.Step} {f.StepProgress:P0}" : string.Empty;
        string check = f.CheckedTimeLeft > 0f ? $" | press check: {f.CheckedChamber}" : string.Empty;
        string refused = !string.IsNullOrEmpty(f.Refused) ? $" | can't {f.Refused}" : string.Empty;
        return $"mag {mag} | chamber {f.Chamber} | slide {(f.SlideLocked ? "locked open" : "closed")} | hammer {(f.HammerCocked ? "cocked" : "down")} | safety {(f.Safety ? "ON" : "off")} | pouch [{pouch}]{step}{check}{refused}";
    }
}

