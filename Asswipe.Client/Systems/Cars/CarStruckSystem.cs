using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Movement;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.Events.Cars;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Items;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Space;
using Asswipe.Systems.Physics;
using BepuPhysics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Cars;

/// <summary>
/// What a car hits falls over here: people go flying as ragdolls and are hurt as by a fall at that speed, those who already lie there
/// are shoved out of its way, and offline things tumble off. Runs right after <see cref="CarStrikeSystem"/>, which finds the hits.
/// </summary>
public sealed class CarStruckSystem : EntitySystem
{
    [Dependency] private CarStrikeSystem _strikes = default!;
    [Dependency] private CarTankSystem _tanks = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private FallSystem _falls = default!;
    [Dependency] private RagdollSystem _ragdolls = default!;
    [Dependency] private HandReachSystem _reach = default!;
    [Dependency] private LooseBodySystem _bodies = default!;
    [Dependency] private TossSystem _tosses = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    private static readonly QueryDescription Down = new QueryDescription().WithAll<RagdollComponent, CombatMovementComponent, TransformComponent>();

    /// <summary>Seconds until a car can hurt someone again who lies in front of it.</summary>
    private const float Again = 0.5f;

    private readonly Dictionary<Entity, float> _hurt = new();
    /// <summary>Things that only have a body once the physics have run.</summary>
    private readonly Dictionary<Entity, Vector3> _waiting = new();
    private readonly List<Entity> _scratch = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -193;

    public override void Update(float deltaTime)
    {
        foreach (var (e, left) in _hurt)
            if (left <= deltaTime || !e.IsAlive()) _hurt.Remove(e); else _hurt[e] = left - deltaTime;
        foreach (var (thing, flies) in _waiting)
            if (!thing.IsAlive() || !thing.Has<RigidBodyComponent>() || Throw(thing, flies)) _waiting.Remove(thing);
        if (deltaTime <= 0f || _strikes.Moving.Count == 0) return;
        _scratch.Clear();
        Core.World.Query(in Down, (Entity e, ref RagdollComponent ragdoll) => { if (ragdoll.Mode is RagdollMode.Active or RagdollMode.Limp && !ragdoll.HoldRoot) _scratch.Add(e); });
        foreach (var body in _scratch)
        foreach (var car in _strikes.Moving)
            Shove(car, body, deltaTime);
    }

    [Event]
    public void OnPerson(Entity<CombatMovementComponent> person, ref CarStruckPersonEvent ev)
    {
        var e = person.Owner;
        if (!_falls.StartFlail(e, ev.Flies)) return;
        Hurt(ev.Car, e, -ev.Impact, ev.Normal);
        _hurt[e] = Again;
        ev.Handled = true;
    }

    /// <summary>Moves someone who lies there out of a car that runs into them.</summary>
    private void Shove(Entity car, Entity body, float dt)
    {
        int slot = car.Get<SpaceComponent>().Slot;
        if (!_ragdolls.TryGetRootBodyPose(body, out var hips, out _) || _spaces.SlotAt(hips) != _ships.Around(slot)) return;
        var rules = _tanks.Rules;
        Vector3 up = CombatMovementSystem.UpOf(body), now = _ragdolls.RootBodyVelocity(body);
        if (_strikes.Touch(car, hips - (up * rules.ItemRadius).ToDouble(), up, now, rules.ItemRadius, rules.ItemRadius * 2f, dt, out var moves) is not { } hit) return;
        if ((moves - now).Length() >= rules.KnockSpeed && _hurt.TryAdd(body, Again)) Hurt(car, body, moves - now, hit.Normal);
        Vector3 shoved = CarStrike.Shoved(now, moves, hit.Normal, up, rules);
        if (shoved != now) _ragdolls.QueueVelocity(body, shoved);
    }

    /// <summary>Hurts every part of a body that the car touches, the heaviest first.</summary>
    /// <param name="comes">How the car comes at them (m/s).</param>
    private void Hurt(Entity car, Entity body, Vector3 comes, Vector3 normal)
    {
        var rules = _tanks.Rules;
        float speed = comes.Length();
        var (damage, harm) = CarStrike.Hurts(speed, rules);
        if (damage <= 0f || !body.Has<RagdollComponent>() || body.Get<RagdollComponent>().Profile is not { IsValid: true } id || Proto.TryIndex<RagdollProfilePrototype>(id.Id!) is not { } profile) return;
        float reach = rules.HurtReach + rules.PersonRadius;
        var bones = SkeletonHierarchy.BoneMap(body);
        Vector3 up = CombatMovementSystem.UpOf(body), way = comes / speed;
        var near = new List<(BoneColliderDefinition Part, Vector3D<double> At)>();
        foreach (var part in profile.Bodies)
        {
            if (!bones.TryGetValue(part.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            var at = BoneColliderMath.GetWorldPose(SkeletonHierarchy.ComputeWorldMatrix(bone), part).Center;
            // They are as wide as they stand: what is on the far side of them is hit too.
            if (_strikes.Touch(car, at - (up * reach).ToDouble(), up, Vector3.Zero, reach, reach * 2f, 0f, out _) != null) near.Add((part, at));
        }
        bool quiet = false;
        foreach (var (part, at) in near.OrderByDescending(n => n.Part.MassFraction).Take(rules.MostHurt))
        {
            if (!body.IsAlive()) return;
            var impact = new RagdollImpactEvent(body, part.Bone, part.Zone, at - (way * part.Radius).ToDouble(), way, speed, damage, normal, harm, quiet);
            quiet = true;
            EventBus.Send(ref impact);
        }
    }

    [Event]
    public void OnThing(Entity<TransformComponent> thing, ref CarStruckItemEvent ev)
    {
        var e = thing.Owner;
        if (_network.IsConnected || !_reach.Loose(e)) return;
        if (e.Has<RigidBodyComponent>() || _bodies.TryLoosen(e))
        {
            if (!Throw(e, ev.Flies)) _waiting[e] = ev.Flies;
            return;
        }
        var from = e.Get<TransformComponent>().Position;
        if (_tosses.Fly(from, ev.Flies, ev.Slot) is var (to, rise))
            AddComponent(e, FloorItemComponent.Tossed(from, to, rise, TurningFrame.Gravity, _gravity.At(from).Length()));
    }

    private bool Throw(Entity thing, Vector3 flies)
    {
        var body = thing.Get<RigidBodyComponent>();
        if (!body.IsCreated) return false;
        if (body.MotionKind == RigidBodyMotionKind.Dynamic) _bepu.SetVelocity(body.Handle, new BodyVelocity(flies, Vector3.Zero));
        return true;
    }
}
