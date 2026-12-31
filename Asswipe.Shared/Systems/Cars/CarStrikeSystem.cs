using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Cars;
using Asswipe.Shared.Prototypes.Cars;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// Cars run into people and into things that lie about. Slowly they push people along, and fast they throw them over
/// (<see cref="CarStruckPersonEvent"/>), which costs the car some of its speed. The server and the client of whoever is hit both move
/// them, as with all movement. Runs right after <see cref="ShipSystem"/> has moved the cars.
/// </summary>
public sealed class CarStrikeSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private CarSpaceSystem _cars = default!;
    [Dependency] private CarTankSystem _tanks = default!;
    [Dependency] private GravitySystem _gravity = default!;

    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, ShipComponent, SpaceComponent>();
    private static readonly QueryDescription People = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>().WithNone<DeadComponent, GhostBodyComponent, AdminGhostComponent>();
    private static readonly QueryDescription Things = new QueryDescription().WithAll<TransformComponent>().WithAny<ItemComponent, FloorItemComponent, ArmorPieceComponent>().WithNone<ParentComponent, CombatMovementComponent>();

    /// <summary>A car slower than this (m/s) hits nothing.</summary>
    private const float Slowest = 0.2f;
    /// <summary>What someone weighs (kg) who doesn't say.</summary>
    private const float Weighs = 80f;
    /// <summary>How far (m) past a car's box something can be and still be hit.</summary>
    private const float Near = 3f;

    private readonly List<Entity> _moving = [], _near = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -194;

    private CarRulesPrototype Rules => _tanks.Rules;

    /// <summary>The cars that move, as of this frame.</summary>
    public IReadOnlyList<Entity> Moving => _moving;

    public override void Update(float deltaTime)
    {
        _moving.Clear();
        if (deltaTime <= 0f) return;
        Core.World.Query(in Cars, (Entity e, ref SpaceComponent space) =>
        {
            if (_ships.MotionOf(space.Slot) is { } motion && (motion.Velocity.Length > Slowest || motion.Turning.Length() > Slowest)) _moving.Add(e);
        });
        foreach (var car in _moving)
        {
            Collect(People, car, _near);
            foreach (var person in _near) HitPerson(car, person, deltaTime);
            Collect(Things, car, _near);
            foreach (var thing in _near) HitThing(car, thing, deltaTime);
        }
    }

    /// <summary>What is around a car, and not on it.</summary>
    private void Collect(QueryDescription what, Entity car, List<Entity> into)
    {
        into.Clear();
        int slot = car.Get<SpaceComponent>().Slot, around = _ships.Around(slot);
        if (_ships.MotionOf(slot) is not { } motion || _ships.HullOf(slot) is not { } hull) return;
        var middle = _spaces.Map.Middle(around) + motion.Position;
        float far = hull.Center.Length() + hull.Half.Length() + Near;
        Core.World.Query(in what, (Entity e, ref TransformComponent t) => { if ((t.Position - middle).Length < far && _spaces.SlotOf(e) == around) into.Add(e); });
    }

    /// <summary>Whether a car hits something upright now.</summary>
    /// <param name="feet">Its lowest point.</param>
    /// <param name="velocity">Its own (m/s).</param>
    /// <param name="car">How the car moves there (m/s).</param>
    /// <returns>The hit, with its normal in the space around the car.</returns>
    public CarStrike.Contact? Touch(Entity e, Vector3D<double> feet, Vector3 up, Vector3 velocity, float radius, float height, float dt, out Vector3 car)
    {
        car = default;
        int slot = e.Get<SpaceComponent>().Slot;
        if (_ships.MotionOf(slot) is not { } motion || !_ships.Between(_ships.Around(slot), slot, out var pose) || _cars.BuildOf(e) is not { } build) return null;
        var stands = e.Get<CarComponent>().Grid.Get<TransformComponent>();
        var there = pose.Of(feet);
        car = motion.VelocityAt(there - _spaces.Map.Middle(slot)).ToFloat();
        var turn = Quaternion.Normalize(Quaternion.Conjugate(stands.Rotation) * pose.TurnFloat);
        var local = Vector3.Transform((there - stands.Position).ToFloat(), Quaternion.Inverse(stands.Rotation));
        if (build.Strike.Find(local, Vector3.Transform(up, turn), Vector3.Transform(velocity - car, turn), radius, height, dt) is not { } hit) return null;
        return hit with { Normal = Vector3.Transform(hit.Normal, Quaternion.Conjugate(turn)) };
    }

    private void HitPerson(Entity car, Entity person, float dt)
    {
        var rules = Rules;
        var reaction = person.Has<HitReactionComponent>() ? person.Get<HitReactionComponent>() : new HitReactionComponent();
        if (reaction.KnockedDown || person.Has<RagdollComponent>() && person.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp) return;
        ref var move = ref person.Get<CombatMovementComponent>();
        ref var stands = ref person.Get<TransformComponent>();
        Vector3 up = CombatMovementSystem.UpOf(person);
        if (Touch(car, stands.Position, up, move.Velocity, rules.PersonRadius, rules.PersonHeight, dt, out var moves) is not { } hit) return;
        // Whoever comes down on it stands on it.
        if (Vector3.Dot(hit.Normal, up) > 0.7f) return;
        // What comes down on them from above pushes them the way it drives, not into the ground.
        Vector3 normal = CarStrike.Shoves(hit.Normal, up);
        if (normal == Vector3.Zero) normal = CarStrike.Shoves(moves, up);
        if (normal == Vector3.Zero) return;
        float closing = Vector3.Dot(moves - move.Velocity, normal), weighs = move.Mass > 0f ? move.Mass : Weighs, mass = _cars.BuildOf(car)!.Layout.Mass;
        bool knocks = closing >= rules.KnockSpeed * MathF.Max(0.1f, reaction.Stability);
        var (struck, slows) = CarStrike.Split(closing, weighs, mass, knocks ? rules.Throws : 0f);
        if (_ships.Decides(car) && slows > 0f)
        {
            var motion = car.Get<ShipComponent>().Motion;
            _ships.Keep(car, motion with { Velocity = motion.Velocity - (normal * slows).ToDouble() });
        }
        Vector3 pushed = normal * struck, was = move.Velocity;
        if (knocks)
        {
            var ev = new CarStruckPersonEvent(car, normal, was - moves, was + pushed + up * (closing * rules.Lifts));
            EventBus.Raise(person, ref ev);
            if (ev.Handled || !person.IsAlive()) return;
            move = ref person.Get<CombatMovementComponent>();
            stands = ref person.Get<TransformComponent>();
        }
        // Someone else's client moves them. In a seat they stay where they are.
        if (!Core.IsServer && person.Has<NetworkIdComponent>() && !person.Has<PredictedLocallyComponent>() || person.Has<HeldInPlaceComponent>()) return;
        stands.Position += (normal * MathF.Max(0f, hit.Depth)).ToDouble();
        move.PendingHitVelocity += pushed;
    }

    private void HitThing(Entity car, Entity thing, float dt)
    {
        var rules = Rules;
        if (!Core.IsServer && thing.Has<NetworkIdComponent>()) return;
        if (thing.Has<ItemPlacementComponent>() && thing.Get<ItemPlacementComponent>().Kind != PlacementKind.Floor ||
            !Core.IsServer && thing.Has<FloorItemComponent>() && thing.Get<FloorItemComponent>().Falling) return;
        var at = thing.Get<TransformComponent>();
        Vector3 up = _gravity.UpAt(at.Position);
        if (Touch(car, at.Position, up, Vector3.Zero, rules.ItemRadius, rules.ItemRadius * 2f, dt, out _) is not { } hit || hit.Closing < rules.KnockItemSpeed) return;
        Vector3 level = Upright.Level(hit.Normal, up), way = level.Length() > 0.1f ? Vector3.Normalize(level) : up;
        var ev = new CarStruckItemEvent(car.Get<SpaceComponent>().Slot, way * hit.Closing * (1f + rules.Throws) + up * (hit.Closing * rules.ItemLifts));
        EventBus.Raise(thing, ref ev);
    }
}
