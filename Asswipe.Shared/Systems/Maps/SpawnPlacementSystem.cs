using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Craft;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Gravity;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Maps;

/// <summary>Place a newly spawned object cleanly on a picked surface, before its first update.</summary>
public sealed class SpawnPlacementSystem : EntitySystem
{
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private GravitySystem _gravity = default!;

    public void Place(Entity entity, in Vector3D<double> point, Quaternion? upright = null)
    {
        if (!entity.IsAlive() || !entity.Has<TransformComponent>()) return;
        var turn = upright ?? QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, _gravity.UpAt(point));
        var up = Vector3.Transform(Vector3.UnitY, turn);
        var rotation = turn * entity.Get<TransformComponent>().Rotation;
        var at = point + up.ToDouble() * CraftClearance(entity);
        _maps.Place(entity, at, rotation);

        if (!entity.Has<ItemComponent>() && !entity.Has<WeaponItemComponent>() &&
            !entity.Has<ArmorPieceComponent>() && !entity.Has<FloorItemComponent>()) return;
        var floor = new FloorItemComponent { To = new Landing(at, up) };
        if (entity.Has<FloorItemComponent>()) entity.Get<FloorItemComponent>() = floor;
        else AddComponent(entity, floor);
    }

    private static float CraftClearance(Entity entity)
    {
        if (entity.Has<TrackAssemblyComponent>())
        {
            var t = entity.Get<TrackAssemblyComponent>();
            return MathF.Max(0.45f, t.RoadWheelRadius + 0.25f);
        }
        if (entity.Has<WheelAssemblyComponent>())
            return MathF.Max(0.25f, entity.Get<WheelAssemblyComponent>().Radius);
        if (entity.Has<HullCageComponent>())
        {
            ref var hc = ref entity.Get<HullCageComponent>();
            var cage = CraftDesign.ResolveHull(ref hc);
            if (cage != null)
            {
                cage.ComputeMassProperties(out _, out _, out var bMin, out _);
                return MathF.Max(0f, -bMin.Y);
            }
        }
        return 0f;
    }
}
