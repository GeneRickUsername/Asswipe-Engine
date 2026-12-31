using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// Spawns attached sub-parts declared in <see cref="AssemblyComponent"/> onto a continuous craft root
/// (<see cref="HullCageComponent"/> or <see cref="FrameGraphComponent"/>) and aligns the craft upright to local gravity.
/// </summary>
public sealed class AssemblySystem : EntitySystem
{
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    private static readonly QueryDescription Fresh = new QueryDescription().WithAll<AssemblyComponent, TransformComponent>().WithAny<HullCageComponent, FrameGraphComponent>();
    private readonly List<Entity> _scratch = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -144;

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Fresh, (Entity e) => { if (Core.IsServer || !e.Has<ReplicatedTag>()) _scratch.Add(e); });
        foreach (var e in _scratch)
        {
            var parts = e.Get<AssemblyComponent>().Parts;
            Disembark(e);
            var stands = Upright(e);
            RemoveComponent<AssemblyComponent>(e);
            foreach (var part in parts)
            {
                var made = Proto.SpawnFromPrototype(part.Proto);
                if (!SkeletonHierarchy.IsAlive(made) || !made.Has<TransformComponent>()) { LogWarning($"'{part.Proto}' can't be placed on craft assembly."); continue; }
                ref var t = ref made.Get<TransformComponent>();
                t.Position = stands.Position + Vector3.Transform(part.At, stands.Rotation).ToDouble();
                t.Rotation = Quaternion.Normalize(stands.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, part.Turn * MathF.PI / 180f));
                t.WorldMatrix = t.LocalMatrix;
                _maps.Adopt(made, with: e);
                _maps.EntitySpawned?.Invoke(made);
            }
        }
    }

    private void Disembark(Entity e)
    {
        var layout = CarLayout.OfCraft(Core.World, e, CardinalSide.North);
        for (int i = 0; i < ShipSystem.Deepest; i++)
        {
            var stands = e.Get<TransformComponent>();
            int slot = _spaces.SlotAt(stands.Position);
            if (_ships.HullOf(slot) is not { } hull || hull.HoldsBox(new SpacePose(stands.Position - _spaces.Map.Middle(slot), stands.Rotation.ToDouble()), layout.Min, layout.Max, ShipHull.Sole) || !_ships.Between(slot, _ships.Around(slot), out var pose)) return;
            _spaces.Cross(e, pose.Of(stands.Position), pose.TurnFloat);
            DirtyReliable<TransformComponent>(e);
        }
    }

    private TransformComponent Upright(Entity e)
    {
        ref var stands = ref e.Get<TransformComponent>();
        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, stands.Rotation)), wanted = _gravity.UpAt(stands.Position);
        if (Vector3.Dot(up, wanted) > 0.99999f) return stands;
        var turn = Data.Gravity.Upright.Toward(up, wanted, Vector3.Transform(Vector3.UnitX, stands.Rotation), MathF.PI);
        stands.Rotation = Quaternion.Normalize(turn * stands.Rotation);
        stands.WorldMatrix = stands.LocalMatrix;
        DirtyReliable<TransformComponent>(e);
        return stands;
    }
}
