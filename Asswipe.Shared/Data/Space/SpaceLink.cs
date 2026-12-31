using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Space;

/// <summary>The way from a space to another that can be seen and touched from it.</summary>
/// <param name="Middle">Of the other space.</param>
/// <param name="Box">Everything the other one holds is in this box round its middle. Null when it goes on around the space.</param>
public readonly record struct SpaceLink(int Slot, SpacePose To, Vector3 Middle, ShipHull? Box)
{
    // Reject short probes before transforming them into each neighbouring vehicle.
    public readonly Vector3D<double> Center = Box is { } hull ? To.Back.Of(Middle.ToDouble() + hull.Center.ToDouble()) : default;
    public readonly double Radius = Box is { } bounds ? bounds.Half.Length() + 0.001 : double.PositiveInfinity;
}
