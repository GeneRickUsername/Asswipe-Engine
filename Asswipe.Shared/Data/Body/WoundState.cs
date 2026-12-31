namespace Asswipe.Shared.Data.Body;

/// <summary>How far along a wound is. A healed one is gone.</summary>
public enum WoundState : byte
{
    /// <summary>It bleeds and takes in dirt.</summary>
    Open,
    /// <summary>It stopped bleeding, but can open again.</summary>
    Clotted,
    /// <summary>Stitched, sealed or bandaged, or the skin was never open.</summary>
    Closed,
}
