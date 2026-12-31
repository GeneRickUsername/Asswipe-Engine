using System.Numerics;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Events.Combat;

/// <summary>
/// A part of a body touched something, softly or hard: it makes a noise, and nothing else (damage is
/// <see cref="RagdollImpactEvent"/>'s). RagdollSystem sends it for simulated bodies, BodyContactSystem for animated ones.
/// </summary>
/// <param name="Point">Where it touched (world).</param>
/// <param name="Normal">Out of the surface.</param>
/// <param name="Speed">How fast it came at the surface (m/s).</param>
public record struct BodyContactEvent(Entity Body, string Bone, HitZone Zone, Vector3D<double> Point, Vector3 Normal, float Speed)
{
    /// <summary>Most touches one body reports in a frame: a flat landing is a few noises, not one for every part.</summary>
    public const int MaxPerBody = 3;

    /// <summary>Moves the <see cref="MaxPerBody"/> fastest of one body's touches into <paramref name="into"/>.</summary>
    public static void AddHardest(List<BodyContactEvent> ofBody, List<BodyContactEvent> into)
    {
        if (ofBody.Count > MaxPerBody) ofBody.Sort(static (a, b) => b.Speed.CompareTo(a.Speed));
        for (int i = 0; i < ofBody.Count && i < MaxPerBody; i++) into.Add(ofBody[i]);
        ofBody.Clear();
    }
}
