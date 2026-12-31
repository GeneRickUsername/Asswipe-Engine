namespace Asswipe.Shared.Prototypes.Body;

/// <summary>What becomes of a liquid that dries where it was spilled.</summary>
public sealed class DriesInto
{
    /// <summary>The gas it becomes, as fast as the liquid of that gas would.</summary>
    public string Into = string.Empty;
    /// <summary>The powder that stays, and its share (0..1) of the weight.</summary>
    public string Leaves = string.Empty;
    public float LeavesShare;
}
