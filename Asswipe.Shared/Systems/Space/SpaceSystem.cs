using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Space;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Space;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Space;

/// <summary>
/// Knows the spaces that are open and which one something is in, and moves things from one to another. Runs before everything
/// that asks where something is.
/// </summary>
public sealed class SpaceSystem : EntitySystem
{
    [Dependency] private MapSystem _maps = default!;

    private static readonly QueryDescription Spaces = new QueryDescription().WithAll<SpaceComponent>();
    private static readonly QueryDescription Players = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    private readonly Dictionary<int, Entity> _entities = new();
    private SpaceMap? _map;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -200;

    public SpaceMap Map => _map ??= new SpaceMap((Proto.TryIndex<SpaceRulesPrototype>(SpaceRulesPrototype.DefaultId) ?? new SpaceRulesPrototype()).Apart);

    public override void Update(float deltaTime) => Look();

    /// <summary>Finds the spaces there are.</summary>
    public void Look()
    {
        _entities.Clear();
        Core.World.Query(in Spaces, (Entity e, ref SpaceComponent space) => _entities[space.Slot] = e);
        foreach (int slot in Map.Open.ToList()) if (!_entities.ContainsKey(slot)) Map.Close(slot);
        foreach (int slot in _entities.Keys) Map.Add(slot);
    }

    public int SlotAt(in Vector3D<double> at) => Map.SlotAt(at);

    /// <summary>The space something is in.</summary>
    public int SlotOf(Entity e) => !Map.Several ? 0 : e.Has<InSpaceComponent>() ? e.Get<InSpaceComponent>().Slot : e.Has<TransformComponent>() ? SlotAt(e.Get<TransformComponent>().Position) : 0;

    /// <summary>The settings entity of a space. Null when it has none.</summary>
    public Entity EntityOf(int slot) => _entities.TryGetValue(slot, out var e) && Core.World.IsAlive(e) ? e : Entity.Null;

    /// <summary>What the map of the space at a point says about itself.</summary>
    public MapInfoComponent InfoAt(in Vector3D<double> at) =>
        EntityOf(SlotAt(at)) is var space && space != Entity.Null && space.Has<MapInfoComponent>() ? space.Get<MapInfoComponent>() : new MapInfoComponent();

    /// <summary>Loads a map as a new space. -1 and why when it can't.</summary>
    public int Open(string map, bool mapInit, out string error)
    {
        error = string.Empty;
        Look();
        int slot = Map.Free();
        if (slot < 0) { error = $"All {SpaceMap.Most} spaces are taken."; return -1; }
        // It counts as open while its map comes in, so whatever spawns there knows where it is.
        Map.Add(slot);
        bool made = _maps.LoadInto(map, Map.Middle(slot), slot, mapInit, out error);
        Look();
        return made ? slot : -1;
    }

    /// <summary>Takes a space and everything in it away. Not while a player is in it.</summary>
    public bool Close(int slot)
    {
        if (slot <= 0 || EntityOf(slot) == Entity.Null) return false;
        bool someone = false;
        Core.World.Query(in Players, (Entity e, ref CombatMovementComponent move) => someone |= move.PlayerControlled && SlotOf(e) == slot);
        if (someone) return false;
        var inside = new List<Entity>();
        Core.World.Query(new QueryDescription().WithAll<TransformComponent>(), (Entity e) => { if (SlotOf(e) == slot) inside.Add(e); });
        foreach (var e in inside) if (Core.World.IsAlive(e)) DespawnEntity(e);
        Look();
        return true;
    }

    /// <summary>
    /// Takes something from one point to another, in the same space or not, turned by <paramref name="turn"/>. What it holds goes
    /// with it. It keeps its speed as <paramref name="turn"/> turns it.
    /// </summary>
    /// <param name="added">Speed (m/s) it gets on top, when the other space moves.</param>
    public void Cross(Entity who, in Vector3D<double> to, Quaternion turn, Vector3 added = default, Vector3 spin = default)
    {
        ref var transform = ref who.Get<TransformComponent>();
        var from = transform.Position;
        transform.Position = to;
        transform.Rotation = Quaternion.Normalize(Quaternion.Concatenate(transform.Rotation, turn));
        transform.WorldMatrix = transform.LocalMatrix;
        if (who.Has<CombatMovementComponent>())
        {
            Turn(who, turn);
            who.Get<CombatMovementComponent>().Velocity += added;
        }
        if (!who.Has<TransformDirtyComponent>()) AddComponent(who, new TransformDirtyComponent());
        var crossed = new SpaceCrossedEvent(from, to, turn, added, spin);
        EventBus.Raise(who, ref crossed);
    }

    private static void Turn(Entity body, Quaternion turn)
    {
        ref var move = ref body.Get<CombatMovementComponent>();
        Vector3 up = CombatMovementSystem.UpOf(body), now = Vector3.Normalize(Vector3.Transform(up, turn));
        float Heading(float yaw) => CombatMovementSystem.YawOf(now, Vector3.Transform(CombatMovementSystem.Forward(up, yaw), turn));
        move.Velocity = Vector3.Transform(move.Velocity, turn);
        move.Yaw = Heading(move.Yaw);
        if (body.Has<BodyUpComponent>()) body.Get<BodyUpComponent>().Up = now;
        if (!body.Has<AimComponent>()) return;
        ref var aim = ref body.Get<AimComponent>();
        if (aim.Initialized) aim.Yaw = Heading(aim.Yaw);
    }

    /// <summary>A root playable map can bring leaf crafts/ships with it, but embedded spaces/stamps can never chain-load further maps.</summary>
    [Event]
    public void OnMapInit(Entity<MapSpaceComponent> ent, ref MapInitEvent ev)
    {
        int around = SlotOf(ent.Owner);
        // Prevent chains of map dependencies: only root world map (slot 0, unstamped) may open a MapSpace, and never itself.
        if (around != 0 || MapSystem.StampOf(ent.Owner) != 0) return;
        if (string.Equals(ent.Comp.Map, _maps.CurrentMapId, StringComparison.OrdinalIgnoreCase))
        {
            LogWarning($"Blocked cyclic MapSpace self-reference '{ent.Comp.Map}'.");
            return;
        }
        int slot = Open(ent.Comp.Map, mapInit: true, out string error);
        if (slot < 0) { LogWarning(error); return; }
        // A ship starts where its marker stands.
        if (EntityOf(slot) is var space && space != Entity.Null && space.Has<ShipComponent>() && ent.Owner.Has<TransformComponent>())
        {
            ref var ship = ref space.Get<ShipComponent>();
            var at = ent.Owner.Get<TransformComponent>();
            ship.Around = around;
            ship.Motion = new ShipMotion(at.Position - Map.Middle(around), new Quaternion<double>(at.Rotation.X, at.Rotation.Y, at.Rotation.Z, at.Rotation.W), default, default, default);
        }
    }
}
