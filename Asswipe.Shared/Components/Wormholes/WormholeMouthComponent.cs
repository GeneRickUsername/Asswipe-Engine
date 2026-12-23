using System.Numerics;
using Asswipe.Shared.Data.Wormholes;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.Wormholes;

/// <summary>An open mouth, on the machine that holds it. It knows both ends, since the other machine may be too far off for a player to
/// have heard of.</summary>
public struct WormholeMouthComponent : IComponent
{
    public Vector3D<double> Center, FarCenter;
    public Quaternion Facing, FarFacing;
    public float Radius, Raise;
    /// <summary>How long the throat between them is (m), where the middle of its floor lies, and whether this is the end toward its -Z.</summary>
    public float Length;
    public Vector3D<double> Throat;
    public bool Flipped;

    public WormholeMouthComponent(in Wormhole hole)
    {
        (Center, Facing) = (hole.Near.Center, hole.Near.Facing);
        (FarCenter, FarFacing) = (hole.Far.Center, hole.Far.Facing);
        (Radius, Raise) = ((float)hole.Radius, (float)hole.Raise);
        (Length, Throat, Flipped) = ((float)hole.Length, hole.Throat, hole.Flipped);
    }

    public readonly Wormhole Hole() => new(new WormholeEnd(Center, Facing), new WormholeEnd(FarCenter, FarFacing), Radius, Length, Throat, Flipped, Raise);
}
