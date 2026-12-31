using System.Numerics;
using Silk.NET.Maths;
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

    public bool MayHitStatic(Vector3D<double> center, Vector3 half)
    {
        if (inner.MayHitStatic(center, half)) return true;
        var links = ships.LinksAt(center);
        float radius = half.Length();
        for (int i = 0; i < links.Count; i++)
        {
            var link = links[i];
            double reach = link.Radius + radius;
            if ((center - link.Center).LengthSquared <= reach * reach &&
                inner.MayHitStatic(link.To.Of(center), new Vector3(radius))) return true;
        }
        return false;
    }

    public bool RaycastWorld(Vector3D<double> origin, Vector3 direction, float maxDistance, out WorldHit hit) =>
        Nearest(origin, direction, maxDistance, inner.RaycastWorld(origin, direction, maxDistance, out hit), false, ref hit);

    public bool RaycastUnderPiles(Vector3D<double> origin, Vector3 direction, float maxDistance, out WorldHit hit) =>
        Nearest(origin, direction, maxDistance, inner.RaycastUnderPiles(origin, direction, maxDistance, out hit), true, ref hit);

    /// <summary>What a point of a ship would run into: everything but that ship itself.</summary>
    /// <param name="ship">The ship's own space.</param>
    public bool RaycastFor(int ship, Vector3D<double> origin, Vector3 direction, float maxDistance, out WorldHit hit) =>
        Nearest(origin, direction, maxDistance, inner.RaycastWorld(origin, direction, maxDistance, out hit), false, ref hit, ship);

    private bool Nearest(Vector3D<double> origin, Vector3 direction, float most, bool found, bool under, ref WorldHit hit, int except = -1)
    {
        var links = ships.LinksAt(origin);
        for (int i = 0; i < links.Count; i++)
        {
            var link = links[i];
            if (link.Slot == except) continue;
            float left = found ? hit.Distance : most;
            double reach = left + link.Radius;
            if ((origin - link.Center).LengthSquared > reach * reach) continue;
            var from = link.To.Of(origin);
            Vector3 way = Vector3.Transform(direction, link.To.TurnFloat);
            // Nothing of a ship is outside its box.
            if (link.Box is { } box && !box.Meets((from - link.Middle.ToDouble()).ToFloat(), way, left)) continue;
            WorldHit there;
            if (!(under ? inner.RaycastUnderPiles(from, way, left, out there) : inner.RaycastWorld(from, way, left, out there))) continue;
            there.HitSlot = link.Slot;
            there.Normal = Vector3.Transform(there.Normal, Quaternion.Conjugate(link.To.TurnFloat));
            (hit, found) = (there, true);
        }
        return found;
    }
}
