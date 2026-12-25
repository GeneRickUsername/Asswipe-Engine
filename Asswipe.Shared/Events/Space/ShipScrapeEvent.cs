using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Events.Space;

/// <summary>Raised on a ship again and again while its hull slides along something solid. Every client works that out for itself.</summary>
/// <param name="Slot">The ship's own space.</param>
/// <param name="Around">The space it flies in.</param>
/// <param name="Point">The middle of where it touches, in the space around it.</param>
/// <param name="Along">How it moves along the surface there (m/s).</param>
/// <param name="Surface">What it slides along; none for bare ground.</param>
public record struct ShipScrapeEvent(int Slot, int Around, Vector3D<double> Point, Vector3 Along, Entity Surface);
