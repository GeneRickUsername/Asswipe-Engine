namespace Asswipe.Shared.Components.Movement;

/// <summary>
/// MGSV-style contextual momentum locomotion sub-states (cancelable by Aim, Dive, Crouch, or Jump so player agency never locks).
/// </summary>
public enum LocomotionAction : byte
{
    None = 0,
    /// <summary>Hard sprint plant-stop: low-CoM lead-leg-out braking slide bleeding speed cleanly to 0.</summary>
    BrakeStop = 1,
    /// <summary>Hard &gt;115° direction reversal at jog/sprint: lead-leg braking slide -&gt; ground-locked 180° pivot push-off!</summary>
    Pivot180 = 2,
    /// <summary>Sprint-to-crouch low-profile boot/knee slide decelerating smoothly into crouch-run or crouch.</summary>
    CrouchSlide = 3,
    /// <summary>MGSV Dolphin Dive: horizontal forward lunge -&gt; forearm/chest shock absorption -&gt; prone slide -&gt; prone/crawl!</summary>
    DolphinDive = 4,
    /// <summary>Whole-body plant-foot pivot for hard acceleration changes: sharp sidestep cuts (65°-115°) and standing/walking reversals (&gt;=95°) where the entire body pivots around one ground-locked foot.</summary>
    FootPivot = 5,
}
