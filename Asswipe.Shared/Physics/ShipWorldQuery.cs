using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Physics;

/// <summary>
/// What is solid, ships included: a line that starts outside one hits its hull, and one that leaves a ship hits what is out there.
/// Wraps whatever answers for one space.
/// </summary>
public sealed class ShipWorldQuery(IWorldQuery inner, ShipSystem ships) : IWorldQuery
{
    public IWorldQuery Inner => inner;

    public bool RaycastWorld(Vector3 origin, Vector3 direction, float maxDistance, out WorldHit hit) =>
        Nearest(origin, direction, maxDistance, inner.RaycastWorld(origin, direction, maxDistance, out hit), false, ref hit);

    public bool RaycastUnderPiles(Vector3 origin, Vector3 direction, float maxDistance, out WorldHit hit) =>
        Nearest(origin, direction, maxDistance, inner.RaycastUnderPiles(origin, direction, maxDistance, out hit), true, ref hit);

    /// <summary>What a point of a ship would run into: everything but that ship itself.</summary>
    /// <param name="ship">The ship's own space.</param>
    public bool RaycastFor(int ship, Vector3 origin, Vector3 direction, float maxDistance, out WorldHit hit) =>
        Nearest(origin, direction, maxDistance, inner.RaycastWorld(origin, direction, maxDistance, out hit), false, ref hit, ship);

    private bool Nearest(Vector3 origin, Vector3 direction, float most, bool found, bool under, ref WorldHit hit, int except = -1)
    {
        foreach (var link in ships.LinksAt(origin.ToDouble()))
        {
            if (link.Slot == except) continue;
            float left = found ? hit.Distance : most;
            Vector3 from = link.To.Of(origin.ToDouble()).ToFloat(), way = Vector3.Transform(direction, link.To.TurnFloat);
            // Nothing of a ship is outside its box.
            if (link.Box is { } box && !box.Meets(from - link.Middle, way, left)) continue;
            WorldHit there;
            if (!(under ? inner.RaycastUnderPiles(from, way, left, out there) : inner.RaycastWorld(from, way, left, out there))) continue;
            there.Normal = Vector3.Transform(there.Normal, Quaternion.Conjugate(link.To.TurnFloat));
            (hit, found) = (there, true);
        }
        return found;
    }
}
