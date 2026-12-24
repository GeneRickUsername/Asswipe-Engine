using System.Numerics;

namespace Asswipe.Shared.Prototypes.Blocks;

/// <summary>A box of a block, in metres from the low corner of its cell (0 to 1 on each axis).</summary>
public sealed class BlockBox
{
    public Vector3 Min = Vector3.Zero;
    public Vector3 Max = Vector3.One;
    public Vector4 Color = Vector4.One;
    public bool Collide = true;
    public bool Visible = true;
    /// <summary>Light goes through it, and gets its colour.</summary>
    public bool Glass;
    /// <summary>Part of the moving leaf of a door: only there while it is shut.</summary>
    public bool Leaf;
}
