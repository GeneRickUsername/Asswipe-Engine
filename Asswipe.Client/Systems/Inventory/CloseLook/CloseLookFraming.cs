using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Models;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Inventory.CloseLook;

/// <summary>How an item without a <see cref="CloseLookComponent"/> of its own is looked at: whole, from its broad side.</summary>
public static class CloseLookFraming
{
    /// <summary>The nearest and farthest that such an item is held from the eyes, and the least that the view shows (m).</summary>
    private const float Near = 0.3f, Far = 0.5f, Least = 0.12f;

    public static CloseLookComponent Of(Entity item, PrototypeManager prototypes)
    {
        var def = item.Has<WeaponItemComponent>() ? prototypes.TryIndex<WeaponDefinitionPrototype>(item.Get<WeaponItemComponent>().Weapon) : null;
        var (min, max) = def != null ? Box(def) : Box(item);
        // A weapon lies across the view. Anything else stays upright, so a bottle isn't on its side.
        var (turn, size) = Broadside(max - min, lying: def != null);
        return new CloseLookComponent
        {
            Size = Vector2.Max(new Vector2(size.X, size.Y), new Vector2(Least)),
            Distance = Math.Clamp(size.X, Near, Far),
            TurnDegrees = turn,
            Center = def != null ? (min + max) / 2f : (min + max) / 2f / item.Get<TransformComponent>().Scale, // an item's own space, before its scale
            Hand = new Vector3(0f, -size.Y / 2f - 0.02f, -0.03f)
        };
    }

    /// <summary>The quarter turns that put the longest side across the view and the shortest one towards the eyes.</summary>
    private static (Vector3 Turn, Vector3 Size) Broadside(Vector3 size, bool lying)
    {
        (Vector3 Turn, Vector3 Size, float Fit) best = (Vector3.Zero, size, float.MinValue);
        for (int x = 0; x <= (lying ? 90 : 0); x += 90)
            for (int y = 0; y <= 90; y += 90)
                for (int z = 0; z <= (lying ? 90 : 0); z += 90)
                {
                    var turned = Vector3.Abs(Vector3.Transform(Vector3.UnitX * size.X, MapMath.Euler(new Vector3(x, y, z)))) +
                        Vector3.Abs(Vector3.Transform(Vector3.UnitY * size.Y, MapMath.Euler(new Vector3(x, y, z)))) +
                        Vector3.Abs(Vector3.Transform(Vector3.UnitZ * size.Z, MapMath.Euler(new Vector3(x, y, z))));
                    float fit = turned.X - turned.Z;
                    if (fit > best.Fit + 1e-4f) best = (new Vector3(x, y, z), turned, fit);
                }
        return (best.Turn, best.Size);
    }

    /// <summary>The box around an item, in its own frame.</summary>
    private static (Vector3 Min, Vector3 Max) Box(Entity item)
    {
        var scale = item.Get<TransformComponent>().Scale;
        var box = item.Has<LoadMeshComponent>() ? ModelFile.Bounds(item.Get<LoadMeshComponent>().MeshPath) : null;
        if (box is { } model) return (model.Min * scale, model.Max * scale);
        // Without a model it is a box as big as its scale, or it has no size at all.
        return scale == Vector3.One ? (new Vector3(-Least), new Vector3(Least)) : (scale / -2f, scale / 2f);
    }

    /// <summary>The box around a weapon, in its own frame.</summary>
    private static (Vector3 Min, Vector3 Max) Box(WeaponDefinitionPrototype def)
    {
        string path = def.Skeleton.Length > 0 ? def.Skeleton : def.Model;
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        void Add(Vector3 low, Vector3 high, Quaternion turn, Vector3 at)
        {
            turn = turn.LengthSquared() > 1e-8f ? Quaternion.Normalize(turn) : Quaternion.Identity;
            for (int i = 0; i < 8; i++)
            {
                var corner = at + Vector3.Transform(new Vector3((i & 1) == 0 ? low.X : high.X, (i & 2) == 0 ? low.Y : high.Y, (i & 4) == 0 ? low.Z : high.Z), turn);
                (min, max) = (Vector3.Min(min, corner), Vector3.Max(max, corner));
            }
        }
        if (!string.IsNullOrWhiteSpace(path) && ModelFile.Bounds(path) is { } box) Add(box.Min * def.ModelScale, box.Max * def.ModelScale, def.ModelRotation, def.ModelPosition);
        else foreach (var part in def.Parts) Add(-part.Size / 2f, part.Size / 2f, part.Rotation, part.Position);
        return min.X <= max.X ? (min, max) : (new Vector3(-0.1f), new Vector3(0.1f));
    }
}
