using Asswipe.Engine.Extensions;
using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Gravity;

/// <summary>Where something let go of comes to lie, and which way is up there.</summary>
public readonly record struct Landing(Vector3D<double> Rest, Vector3 Up)
{
    /// <summary>How far a place is above it (m).</summary>
    public double Above(in Vector3D<double> at) => Vector3D.Dot(at - Rest, Up.ToDouble());
}
