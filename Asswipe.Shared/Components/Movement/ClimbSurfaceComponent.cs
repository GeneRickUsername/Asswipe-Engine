using Asswipe.Shared.Combat;

namespace Asswipe.Shared.Components.Movement;

/// <summary>Terrain category for HackMaster-inspired Climbing skill checks.</summary>
public enum ClimbTerrainKind
{
    /// <summary>Ladders, rungs, dedicated handholds (trivial).</summary>
    Ladder,
    /// <summary>Trees, brick/stone facades, parkour structures, beams.</summary>
    Structure,
    /// <summary>Rough cliff faces, craggy rock.</summary>
    RoughCliff,
    /// <summary>Sheer cliffs, smooth walls, glass — impossible save for a Master.</summary>
    SheerSmooth
}

/// <summary>Declares how difficult a surface is to climb for <c>Climbing</c> skill checks.</summary>
public struct ClimbSurfaceComponent : IComponent
{
    public ClimbTerrainKind Kind;

    public readonly TaskDifficulty Difficulty => Kind switch
    {
        ClimbTerrainKind.Ladder => TaskDifficulty.Trivial,
        ClimbTerrainKind.Structure => TaskDifficulty.Average,
        ClimbTerrainKind.RoughCliff => TaskDifficulty.Difficult,
        ClimbTerrainKind.SheerSmooth => TaskDifficulty.VeryDifficult,
        _ => TaskDifficulty.Average
    };

    public readonly bool MasterOnly => Kind == ClimbTerrainKind.SheerSmooth;
}
