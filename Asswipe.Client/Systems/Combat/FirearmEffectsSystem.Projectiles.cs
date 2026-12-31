using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Client.Systems.Particles;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Weapons;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

[NotReplicated]
public struct ProjectileComponent : IComponent
{
    public Entity Shooter;
    public string Ammo;
    public DamageInput Input;
    public float Remaining;
    public int Hits;
    public Entity IgnoreEntity;
    public HashSet<(Entity Target, string Bone)> Crossed;
    public Entity TracerEntity;
    public bool InWater;
    public bool IsTracer;
    public Vector3 TracerColor;
    public float Travelled;
    public float InitialBaseDamage;
}

public sealed partial class FirearmEffectsSystem
{
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private AirSystem _air = default!;
    [Dependency] private SeaSystem _sea = default!;
    [Dependency] private BulletTracerSystem _tracers = default!;
    [Dependency] private ParticleSystem _particles = default!;
    [Dependency] private ExplosiveSystem _explosives = default!;
    [Dependency] private PlanetaryShellSystem _planetaryShells = default!;
    private static readonly QueryDescription Flying = new QueryDescription().WithAll<ProjectileComponent, TransformComponent>();
    private readonly List<Entity> _flying = [];

    private void Launch(in FirearmTriggerEvent shot, AmmoPrototype ammo, float range)
    {
        var bullet = shot.Projectile;
        // Remote shots carry a prototype id, never another world's entity handle.
        if (!SkeletonHierarchy.IsAlive(bullet)) bullet = Core.World.Create(ammo.ToComponent());
        var data = bullet.Get<AmmunitionComponent>();
        var input = ammo.ToInput().WithDirection(shot.Direction);
        input.Ammo = data;
        input.MassKg = MathF.Max(0.0001f, data.ProjectileMassGrams * 0.001f);
        input.VelocityMps = data.MuzzleVelocityMps;
        var at = shot.Origin;
        // Leave the rotating vehicle frame at launch so the bullet doesn't turn with the car.
        for (int depth = 0; depth < 8; depth++)
        {
            int slot = _spaces.SlotAt(at), parent = _ships.Around(slot);
            if (parent < 0 || !_ships.Between(slot, parent, out var pose)) break;
            var next = pose.Of(at);
            if (_spaces.SlotAt(next) != parent) break;
            var velocity = Vector3.Transform(input.Direction * input.VelocityMps, pose.TurnFloat) + _ships.VelocityAt(slot, at);
            input.VelocityMps = velocity.Length();
            input = input.WithDirection(velocity);
            at = next;
        }
        bool supersonic = input.VelocityMps >= 340f;
        Entity tracerEnt = Entity.Null;
        if (ammo.Tracer || supersonic)
        {
            var col = ammo.Tracer
                ? new Vector4(ammo.TracerColor.X, ammo.TracerColor.Y, ammo.TracerColor.Z, 1f)
                : new Vector4(1.0f, 0.90f, 0.65f, 0.75f);
            float thick = ammo.Tracer ? 0.015f : 0.007f;
            tracerEnt = _tracers.SpawnTracer(at, at + (input.Direction * 0.25f).ToDouble(), col, thick);
        }
        AddComponent(bullet, new TransformComponent { Position = at });
        AddComponent(bullet, new ProjectileComponent
        {
            Shooter = shot.Shooter, Ammo = shot.Ammo, Input = input, Remaining = range,
            IgnoreEntity = shot.Shooter, Crossed = new HashSet<(Entity Target, string Bone)>(),
            TracerEntity = tracerEnt, IsTracer = ammo.Tracer, TracerColor = ammo.TracerColor,
            InitialBaseDamage = input.BaseDamage
        });
    }

    /// <summary>Computes Splicer energy beam/pulse distance attenuation multiplier in [<paramref name="minFactor"/>, 1].</summary>
    public static float ComputeEnergyAttenuation(float distanceM, float startM, float endM, float minFactor)
    {
        float min = Math.Clamp(minFactor, 0.05f, 1f);
        if (startM <= 0f || endM <= startM || distanceM <= startM) return 1f;
        float t = Math.Clamp((distanceM - startM) / (endM - startM), 0f, 1f);
        return 1f - (1f - min) * t * t;
    }

    private void AdvanceShots(float dt)
    {
        _flying.Clear();
        Core.World.Query(in Flying, (Entity e) => _flying.Add(e));
        foreach (var e in _flying)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            var flight = e.Get<ProjectileComponent>();
            var startPos = e.Get<TransformComponent>().Position;
            var at = startPos;
            bool alive = Advance(e, ref flight, ref at, dt);
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            if (SkeletonHierarchy.IsAlive(flight.TracerEntity) && flight.TracerEntity.Has<BulletTracerComponent>())
            {
                ref var tr = ref flight.TracerEntity.Get<BulletTracerComponent>();
                tr.Start = startPos;
                tr.End = at;
                if (!alive) tr.Detaching = true;
            }
            if (!alive) { DespawnEntity(e); continue; }
            e.Get<ProjectileComponent>() = flight;
            e.Get<TransformComponent>().Position = at;
        }
    }

    private bool Advance(Entity projectileEntity, ref ProjectileComponent flight, ref Vector3D<double> at, float dt)
    {
        ref var input = ref flight.Input;

        // Medium physics: atmospheric density drag in air (0 in vacuum) and 800x hydrodynamic drag + cavitation wake in water.
        bool inWater = _sea.Any && _sea.Into(at, true) is { Over: < 0f };
        if (inWater && !flight.InWater)
        {
            flight.InWater = true;
            _sound.PlayAt(at, "Splash", 0.35f, 1.55f);
            // Switch tracer to white cavitation bubble streak underwater.
            if (SkeletonHierarchy.IsAlive(flight.TracerEntity) && flight.TracerEntity.Has<BulletTracerComponent>())
                flight.TracerEntity.Get<BulletTracerComponent>().Detaching = true;
            flight.TracerEntity = _tracers.SpawnTracer(at, at + (input.Direction * 0.25f).ToDouble(), new Vector4(0.86f, 0.95f, 1.0f, 0.9f), 0.016f, 0.14f);
        }
        float density = inWater ? ProjectileMedium.WaterDensity : ProjectileMedium.AirDensity(_air.AirAt(at).Pressure);
        if (input.Ammo.ZeroGravityDrop)
        {
            // Ruin Splicer energy weapons: zero bullet drop / drag slowdown; fast beams attenuate sharply with range while slow orbs keep full punch.
            if (input.Ammo.RangeFalloffStartM > 0f && input.Ammo.RangeFalloffEndM > input.Ammo.RangeFalloffStartM && flight.InitialBaseDamage > 0f)
                input.BaseDamage = flight.InitialBaseDamage * ComputeEnergyAttenuation(flight.Travelled, input.Ammo.RangeFalloffStartM, input.Ammo.RangeFalloffEndM, input.Ammo.MinFalloffFactor);
        }
        else
        {
            float newSpeed = ProjectileMedium.StepSpeed(input.VelocityMps, input.MassKg, input.Ammo.ProjectileDiameterMm, input.Ammo.DragCoefficient, density, dt);
            if (newSpeed < input.VelocityMps && input.VelocityMps > 1f)
                input.BaseDamage *= MathF.Sqrt(newSpeed / input.VelocityMps);
            input.VelocityMps = newSpeed;
        }
        if (input.VelocityMps <= 8f) return false;

        // Planetary-scale artillery handoff: large, high-velocity shells seamlessly transition into a lightweight
        // double-precision (Position, Velocity) tuple once they leave local space.
        if (PlanetaryShellSystem.QualifiesForPlanetaryFlight(input.MassKg, input.VelocityMps, flight.Travelled))
        {
            float tntKg = MathF.Max(0.25f, input.MassKg * 0.35f);
            int shrapnelCount = 24;
            float shrapnelDmg = 45f;
            if (SkeletonHierarchy.IsAlive(projectileEntity) && projectileEntity.Has<Asswipe.Shared.Components.Combat.ExplosiveComponent>())
            {
                ref readonly var exp = ref projectileEntity.Get<Asswipe.Shared.Components.Combat.ExplosiveComponent>();
                tntKg = MathF.Max(0.05f, exp.TntKg);
                shrapnelCount = exp.ShrapnelCount;
                shrapnelDmg = exp.ShrapnelDamage;
            }
            var vel = (input.Direction * input.VelocityMps).ToDouble();
            _planetaryShells.Promote(at, vel, input.MassKg, input.Ammo.ProjectileDiameterMm, input.Ammo.DragCoefficient,
                tntKg, shrapnelCount, shrapnelDmg, flight.Shooter, flight.Ammo, flight.TracerColor);
            return false;
        }

        while (dt > 0f && flight.Remaining > 0f && input.VelocityMps > 8f)
        {
            float length = MathF.Min(flight.Remaining, dt * input.VelocityMps);
            flight.Travelled += length;
            bool penetrated = false;
            foreach (var piece in _wormholes.Along(at, input.Direction, length))
            {
                if (piece.Before > 0f) { flight.Crossed.Clear(); flight.IgnoreEntity = Entity.Null; }
                bool wall = Core.WorldQuery.RaycastWorld(piece.Origin, piece.Direction, piece.Length, out var stop);
                if (_damage.TraceShot(piece.Origin, piece.Direction, wall ? stop.Distance : piece.Length,
                    out var hit, out var localDirection, flight.IgnoreEntity, flight.Crossed))
                {
                    float used = piece.Before + hit.Distance;
                    flight.Remaining -= used;
                    dt -= used / input.VelocityMps;
                    at = piece.Origin + (piece.Direction * hit.Distance).ToDouble();
                    input.Direction = piece.Direction;
                    var applied = _damage.ApplyHit(hit, input.WithDirection(localDirection), flight.Shooter);
                    LocalHits++;
                    bool keptGoing = ++flight.Hits < _damage.MaxTargetsPerShot && _damage.ContinueShot(ref input, applied.Result);
                    if (keptGoing && applied.Result.BodyDamage > 0f)
                    {
                        // Exit blood-mist burst along the bullet's onward path.
                        _particles.EmitBlood(at + (piece.Direction * 0.12f).ToDouble(), piece.Direction, 0.45f, Math.Clamp(input.VelocityMps * 0.02f, 2.5f, 9f), source: hit.Target);
                    }
                    // Explosive projectile penetration / APHE delay-fuse hook
                    if (_explosives.NotifyPenetration(projectileEntity, 0.14f, stopped: !keptGoing, at)) return false;
                    if (!keptGoing) return false;
                    flight.Crossed.Add((hit.Target, hit.Bone));
                    penetrated = true;
                    break;
                }
                if (wall)
                {
                    at = piece.Origin + (piece.Direction * stop.Distance).ToDouble();
                    _explosives.NotifyPenetration(projectileEntity, 0.25f, stopped: true, at);
                    return false;
                }
                at = piece.Origin + (piece.Direction * piece.Length).ToDouble();
                input.Direction = piece.Onward;
            }
            if (penetrated) continue;
            flight.Remaining -= length;
            return flight.Remaining > 0f;
        }
        return dt <= 0f && flight.Remaining > 0f && input.VelocityMps > 8f;
    }
}
