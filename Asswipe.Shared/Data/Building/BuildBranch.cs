namespace Asswipe.Shared.Data.Building;

/// <summary>What a builder can specialize in.</summary>
public enum BuildBranch : byte
{
    /// <summary>Frames, plates, doors and hull seams.</summary>
    Structures,
    /// <summary>Weapons, armor and tools.</summary>
    Smithing,
    /// <summary>Boards, wiring and machine controls.</summary>
    Electronics,
    /// <summary>Pipes, tanks and pumps.</summary>
    Plumbing,
}
