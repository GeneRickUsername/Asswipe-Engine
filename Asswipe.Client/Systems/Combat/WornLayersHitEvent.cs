using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Raised on each piece that someone who is hit wears. Whoever knows what the piece is made of, besides its panels, adds what the hit goes through to
/// <paramref name="Into"/>. An index after those of the panels wears out the same way, in the piece's own integrity.
/// </summary>
public readonly record struct WornLayersHitEvent(CharacterRayHit Hit, Vector3D<double> From, Vector3 Direction, float Reach, List<ArmorPanelHit> Into);
