using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// Puts down what comes with a grid (<see cref="AssemblyComponent"/>), once its blocks are there, and stands it up the way gravity pulls.
/// Someone aboard a ship can put one down outside: that one goes into the space around the ship. Only whoever decides does it.
/// </summary>
public sealed class AssemblySystem : EntitySystem
{
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    private static readonly QueryDescription Fresh = new QueryDescription().WithAll<AssemblyComponent, BlockGridComponent, TransformComponent>();
    private readonly List<Entity> _scratch = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -144; // once BlockGridSystem has built it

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
                if (!SkeletonHierarchy.IsAlive(made) || !made.Has<TransformComponent>()) { LogWarning($"'{part.Proto}' can't be put on a grid."); continue; }
                ref var t = ref made.Get<TransformComponent>();
                t.Position = BlockGridSystem.ToWorld(stands, part.At);
                t.Rotation = Quaternion.Normalize(stands.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, part.Turn * MathF.PI / 180f));
                t.WorldMatrix = t.LocalMatrix;
                _maps.Adopt(made, with: e);
                _maps.EntitySpawned?.Invoke(made);
            }
        }
    }

    /// <summary>
    /// Takes a grid that isn't wholly in the box of the ship whose space it is in out into the space around that. Nobody outside a ship
    /// can touch what is in its space but not in its box.
    /// </summary>
    private void Disembark(Entity e)
    {
        var layout = CarLayout.Of(e.Get<BlockGridComponent>().Grid, Core.Blocks, BlockSide.North);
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
