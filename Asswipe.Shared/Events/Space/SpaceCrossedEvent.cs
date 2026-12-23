using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Events.Space;

/// <summary>Raised on something right after it went from one space to another, or through a wormhole. A point p that belongs to it
/// is now at <c>To + Turn * (p - From)</c>, and its speed, once turned, has <c>Added</c> on top.</summary>
public readonly record struct SpaceCrossedEvent(Vector3D<double> From, Vector3D<double> To, Quaternion Turn, Vector3 Added = default);
