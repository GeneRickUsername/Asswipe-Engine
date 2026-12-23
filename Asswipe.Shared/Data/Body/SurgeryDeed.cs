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
}
