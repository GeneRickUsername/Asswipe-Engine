namespace Asswipe.Shared.Data.Body;

/// <summary>What a finished step of surgery does.</summary>
public enum SurgeryDeed : byte
{
    /// <summary>A new cut, where the skin was whole.</summary>
    CutOpen,
    /// <summary>One layer further in, or back out.</summary>
    Deeper,
    Shallower,
    Clean,
    /// <summary>What is stuck in it comes out.</summary>
    Pull,
    /// <summary>A broken bone is in place, but doesn't hold yet.</summary>
    Set,
    /// <summary>It heals from here.</summary>
    Close,
    /// <summary>The organ behind it works better.</summary>
    Mend,

    /// <summary>The organ behind it comes out, the one in hand goes in its empty place, or that is joined.</summary>
    TakeOrgan,
    PutOrgan,
    JoinOrgan,

    /// <summary>The blood to an arm or leg is held back.</summary>
    TieOff,
    /// <summary>The arm or leg comes off, the one in hand goes in its place, or that is joined.</summary>
    TakeLimb,
    PutLimb,
    JoinLimb,

    /// <summary>A machine part gets power, or is repaired.</summary>
    Charge,
    Repair,
}
