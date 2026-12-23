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
    public float Radius;

    public WormholeMouthComponent(in Wormhole hole)
    {
        (Center, Facing) = (hole.Near.Center, hole.Near.Facing);
        (FarCenter, FarFacing) = (hole.Far.Center, hole.Far.Facing);
        Radius = (float)hole.Radius;
    }

    public readonly Wormhole Hole() => new(new WormholeEnd(Center, Facing), new WormholeEnd(FarCenter, FarFacing), Radius);
}
