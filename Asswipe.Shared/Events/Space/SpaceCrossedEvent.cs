using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Events.Space;

/// <summary>Raised on something right after it went from one space to another, or through a wormhole. A point p that belongs to it
/// is now at <c>To + Turn * (p - From)</c>.</summary>
public readonly record struct SpaceCrossedEvent(Vector3D<double> From, Vector3D<double> To, Quaternion Turn);
