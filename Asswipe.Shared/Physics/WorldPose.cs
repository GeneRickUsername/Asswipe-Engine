using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Physics;

/// <summary>Where a physics body is in the world. The simulation itself counts from <see cref="PhysicsContext.Origin"/>.</summary>
public readonly record struct WorldPose(Vector3D<double> Position, Quaternion Orientation);
