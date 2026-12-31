using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Shared.Maps;

/// <summary>Where a stamped level's own origin goes, how it is turned, and the number of the stamp.</summary>
public readonly record struct StampPlace(Vector3D<double> At, Quaternion Turn, int Stamp);

/// <summary>What of a level a stamp uses, and how big it is.</summary>
public static class LevelStamping
{
    /// <summary>Whether something of a level comes along. Its sun, planets and moons don't, because the world has its own.</summary>
    /// <param name="own">It gets a space of its own, so its settings come too.</param>
    public static bool Keeps(PrototypeManager prototypes, MapEntity e, bool own)
    {
        if (prototypes.Has<PlanetComponent>(e) || prototypes.Has<SolarBodyComponent>(e)) return false;
        if (prototypes.Has<LightComponent>(e) && prototypes.Get<LightComponent>(e).LightType == LightType.Directional) return false;
        return own || !prototypes.Has<MapInfoComponent>(e);
    }

    /// <summary>The box round everything a level has, from its origin.</summary>
    public static ShipHull Bounds(PrototypeManager prototypes, MapDocument level)
    {
        Vector3 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
        void Add(in TransformComponent t, Vector3 from, Vector3 to)
        {
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) != 0 ? to.X : from.X, (i & 2) != 0 ? to.Y : from.Y, (i & 4) != 0 ? to.Z : from.Z);
                Vector3 at = t.Position.ToFloat() + Vector3.Transform(corner, t.Rotation);
                (low, high) = (Vector3.Min(low, at), Vector3.Max(high, at));
            }
        }
        foreach (var e in level.Entities)
        {
            if (!Keeps(prototypes, e, own: false) || !prototypes.Has<TransformComponent>(e)) continue;
            var t = prototypes.Get<TransformComponent>(e);
            if (prototypes.Has<MapBrushComponent>(e)) { var half = prototypes.Get<MapBrushComponent>(e).Size * 0.5f; Add(t, -half, half); }
            else if (prototypes.Has<HullCageComponent>(e))
            {
                var hc = prototypes.Get<HullCageComponent>(e);
                var cage = Asswipe.Shared.Craft.CraftDesign.ResolveHull(ref hc);
                if (cage != null)
                {
                    cage.ComputeMassProperties(out _, out _, out var minB, out var maxB);
                    Add(t, minB, maxB);
                }
            }
            // Someone stands on a spawn point, and everything else is taken to be about as big as a table.
            else if (prototypes.Has<SpawnPointComponent>(e)) Add(t, Vector3.Zero, new Vector3(0f, 2f, 0f));
            else if (!prototypes.Has<LevelStampComponent>(e)) Add(t, new Vector3(-0.5f, 0f, -0.5f), new Vector3(0.5f, 1f, 0.5f));
        }
        return low.X > high.X ? new ShipHull(Vector3.Zero, Vector3.One) : new ShipHull((low + high) * 0.5f, (high - low) * 0.5f);
    }
}
