using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Events.Space;

/// <summary>Raised on a ship when it hits something solid or comes down on it. Every client works that out for itself.</summary>
/// <param name="Slot">The ship's own space.</param>
/// <param name="Around">The space it flies in.</param>
/// <param name="Point">Where, in the space around it.</param>
/// <param name="Normal">Out of what it hit.</param>
/// <param name="Speed">How fast it came at that (m/s).</param>
/// <param name="Surface">What it hit; none for bare ground.</param>
public record struct ShipCrashEvent(int Slot, int Around, Vector3D<double> Point, Vector3 Normal, float Speed, Entity Surface);
