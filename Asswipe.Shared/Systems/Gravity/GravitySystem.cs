using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Prototypes.Gravity;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Gravity;

/// <summary>
/// Knows everything that pulls, and turns bodies to stand the way it pulls. Everyone asks <see cref="At"/>: walking, thrown
/// things, and the client's physics. Runs before movement.
/// </summary>
public sealed class GravitySystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private RailsSystem _rails = default!;
    [Dependency] private MagneticBootSystem _boots = default!;
    [Dependency] private AirstreamSystem _stream = default!;

    private static readonly QueryDescription Planets = new QueryDescription().WithAll<PlanetComponent, TransformComponent>();
    private static readonly QueryDescription Boxes = new QueryDescription().WithAll<GravityBoxComponent, TransformComponent>();

    private readonly List<GravityPlanet> _planets = [];
    private readonly List<GravityRoom> _rooms = [];

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -90;

    public GravityField Field { get; } = new();

    public GravityRulesPrototype Rules { get; private set; } = new();

    /// <summary>The pull somewhere, in g.</summary>
    public Vector3 At(in Vector3D<double> at) => Field.At(at);

    /// <summary>What else moves something (m/s^2): the wind, and in a place that turns the push to the side.</summary>
    public Vector3 DriftAt(in Vector3D<double> at, Vector3 velocity) => Field.DriftAt(at, velocity);

    /// <summary>Which way is up somewhere: against the pull, or +Y where nothing pulls.</summary>
    public Vector3 UpAt(in Vector3D<double> at) => At(at) is var pull && pull.Length() is var strength && strength >= MathF.Max(1e-4f, Rules.Weightless) ? -pull / strength : Vector3.UnitY;

    /// <summary>Where something let go of comes to lie. It stays where it is when nothing pulls, or there is nothing below.</summary>
    public Landing Land(in Vector3D<double> from)
    {
        Vector3 up = UpAt(from);
        bool falls = At(from).Length() >= Rules.Weightless && Core.WorldQuery is { } world && world.RaycastWorld(from, -up, Rules.LongestDrop, out var hit) && (_drop = hit.Distance) >= 0f;
        return new Landing(falls ? from - (up * _drop).ToDouble() : from, up);
    }

    private float _drop;

    public override void Update(float deltaTime)
    {
        Rules = Proto.TryIndex<GravityRulesPrototype>(GravityRulesPrototype.DefaultId) ?? Rules;
        _planets.Clear();
        _rooms.Clear();
        Core.World.Query(in Planets, (Entity e, ref PlanetComponent planet, ref TransformComponent t) =>
        {
            var center = t.WorldMatrix.GetTranslation();
            _planets.Add(new GravityPlanet(center.LengthSquared > 1e-6 ? center : t.Position, planet.Gravity > 0f ? planet.Gravity : 1f,
                planet.GravityReach > 0f ? planet.GravityReach : double.PositiveInfinity, _spaces.SlotOf(e), planet.Radius));
        });
        Core.World.Query(in Boxes, (ref GravityBoxComponent box, ref TransformComponent t) => _rooms.Add(new GravityRoom(t.Position + Vector3.Transform(box.Offset, t.Rotation).ToDouble(), t.Rotation, box.Size * 0.5f, box.Strength, Rules.Border)));
        Field.Spaces = _spaces.Map;
        var skies = new List<GravitySky>();
        foreach (int slot in _planets.Select(p => p.Slot).Distinct()) if (_rails.SkyOver(slot) is { } sky) skies.Add(sky);
        Field.Skies = skies;
        Field.Set(_planets, _rooms);
    }

    /// <summary>
    /// Turns a body toward the way it is pulled, and gives back its up. In the air it turns about its center of mass, and
    /// otherwise about its feet. It keeps looking the same way as it turns. Needs a <see cref="BodyUpComponent"/>.
    /// </summary>
    public Vector3 Stand(Entity body, ref CombatMovementComponent move, ref TransformComponent transform, float dt)
    {
        ref var stands = ref body.Get<BodyUpComponent>();
        bool first = stands.Up.LengthSquared() < 0.5f;
        Vector3 up = first ? Vector3.Normalize(Vector3.Transform(Vector3.UnitY, transform.Rotation)) : stands.Up;
        float centerHeight = Asswipe.Shared.Physics.BodyCenterOfMass.LiveCenterHeight(body, in move, up, Proto, Rules.CenterHeight);
        var center = transform.Position + (up * centerHeight).ToDouble();
        Vector3 pull = At(center);
        bool held = stands.Held;
        stands.Held = !first && !Field.Firm(center) && _boots.Holds(body, ref move, ref transform, ref stands, up, ref pull, held);
        float strength = pull.Length();
        // Running along a spinning ring makes one slightly heavier or lighter, and a jump there drifts to the side.
        // Clamp grounded Coriolis weight shift so walking spinward/anti-spinward feels stable without weird inertia spikes.
        Vector3 drift = stands.Held ? Vector3.Zero : DriftAt(center, move.Velocity);
        // In the air, that which an open car or ship drives through takes them along.
        if (!stands.Held && !move.Grounded) drift += _stream.PushAt(center, move.Velocity);
        if (!stands.Held && !move.Grounded && Field.At(center, move.Velocity) == Vector3.Zero) strength = 0f;
        stands.Drift = move.Grounded ? Vector3.Zero : Upright.Level(stands.Drift + drift * dt, up);
        bool weightless = strength < MathF.Max(1e-4f, Rules.Weightless);
        float coriolisWeight = weightless ? 0f : Vector3.Dot(drift, pull / strength) / TurningFrame.Gravity;
        if (move.Grounded) coriolisWeight = Math.Clamp(coriolisWeight, -0.15f, 0.15f);
        move.Weight = weightless ? strength : MathF.Max(0f, strength + coriolisWeight);
        if (weightless) return stands.Up = up;
        Vector3 wanted = -pull / strength;
        // It starts out standing right, and has a heading only once it moves.
        if (first || !move.Initialized) return stands.Up = wanted;

        var turn = Upright.Toward(up, wanted, Vector3.Cross(CombatMovementSystem.Forward(up, move.Yaw), up), Rules.TurnSpeed * MathF.PI / 180f * dt);
        if (turn.IsIdentity) return up;
        if (!move.Grounded && move.Mode == MovementMode.Airborne) return Turn(body, ref move, ref transform, center, turn, centerHeight);
        // Whoever walks round a curved floor (a spinning ring or an edge) keeps their tangential momentum aligned with the floor.
        if (stands.Held || move.Grounded) move.Velocity = Vector3.Transform(move.Velocity, turn);
        return Turn(body, ref move, ref transform, transform.Position, turn, 0f);
    }

    /// <summary>Turns a body about a point of it, and gives back its new up. Where it looks turns with it.</summary>
    /// <param name="pivot">Where that point is in the world, after the turn.</param>
    /// <param name="height">How high over the feet it is (m).</param>
    public Vector3 Turn(Entity body, ref CombatMovementComponent move, ref TransformComponent transform, in Vector3D<double> pivot, Quaternion turn, float height)
    {
        Vector3 up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, transform.Rotation)), now = Vector3.Normalize(Vector3.Transform(up, turn));
        float Heading(float yaw) => CombatMovementSystem.YawOf(now, Vector3.Transform(CombatMovementSystem.Forward(up, yaw), turn));
        if (!turn.IsIdentity)
        {
            if (body.Has<AimComponent>()) { ref var aim = ref body.Get<AimComponent>(); if (aim.Initialized) aim.Yaw = Heading(aim.Yaw); }
            if (move.ArenaCarry != 0) move.ArenaCarryYaw = Heading(move.ArenaCarryYaw);
            move.Yaw = Heading(move.Yaw);
            transform.Rotation = Quaternion.Normalize(Quaternion.Concatenate(transform.Rotation, turn));
        }
        transform.Position = pivot - (now * height).ToDouble();
        if (body.Has<BodyUpComponent>()) body.Get<BodyUpComponent>().Up = now;
        return now;
    }
}
