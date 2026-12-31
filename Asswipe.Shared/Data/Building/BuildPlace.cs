using Asswipe.Shared.Data.Spills;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Building;

/// <summary>Where someone works: on a loose item, machine shell, panel socket, or on bare ground.</summary>
public readonly record struct BuildPlace(Entity Grid, SpillCell Cell, CardinalSide Side, Entity Item, Vector3D<double> Point, float Yaw = 0f, CardinalSide Edge = default)
{
    public bool OnGround => Grid == Entity.Null && Item == Entity.Null;
}
