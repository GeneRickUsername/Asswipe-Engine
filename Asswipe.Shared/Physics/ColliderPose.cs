using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Physics;

/// <summary>World placement of one bone collider: centre (double, planet scale) and orientation (no scale).</summary>
public readonly record struct ColliderPose(Vector3D<double> Center, Quaternion Rotation);

