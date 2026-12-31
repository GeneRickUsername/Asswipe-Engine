using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Weapons;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Lightweight value-type record for a planetary-scale artillery shell in flight.
/// Uses a double-precision <c>(Position, Velocity)</c> tuple so shells can arc tens or hundreds of kilometers around
/// curved planets/moons with zero ECS entity overhead (300-player scalable).
/// </summary>
public struct PlanetaryShell
{
    public (Vector3D<double> Position, Vector3D<double> Velocity) State;
    public float MassKg;
    public float DiameterMm;
    public float DragCoefficient;
    public float TntKg;
    public int ShrapnelCount;
    public float ShrapnelDamage;
    public float AgeSeconds;
    public float MaxLifetimeSeconds;
    public Entity Shooter;
    public string Ammo;
    public Vector3 TracerColor;
}

/// <summary>
/// Planetary-scale artillery simulation: large, high-velocity shells seamlessly transition out of local ECS projectiles
/// into lightweight <c>(Vector3D&lt;double&gt; Position, Vector3D&lt;double&gt; Velocity)</c> tuples once they clear local space.
/// Integrates double-precision planetary gravity (<see cref="GravitySystem"/>) + altitude-dependent atmospheric drag
/// (<see cref="AirSystem"/>), then triggers full TNT-equivalent detonation (<see cref="ExplosiveSystem"/>) on re-entry impact.
/// </summary>
public sealed class PlanetaryShellSystem : EntitySystem
{
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private AirSystem _air = default!;
    [Dependency] private ExplosiveSystem _explosives = default!;
    [Dependency] private BulletTracerSystem _tracers = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -59;

    /// <summary>Minimum projectile mass (kg) eligible for planetary tuple transition (~40mm+ cannon/mortar/howitzer/railgun).</summary>
    public const float MinShellMassKg = 0.45f;
    /// <summary>Minimum speed (m/s) eligible for planetary tuple transition.</summary>
    public const float MinTransitionSpeedMps = 180f;
    /// <summary>Distance travelled locally (m) before a qualifying heavy shell promotes into planetary tuple flight.</summary>
    public const float TransitionDistanceMeters = 250f;
    /// <summary>Standard gravity constant (m/s^2 per g).</summary>
    public const double GravityScaleMps2 = 9.81;

    private readonly List<PlanetaryShell> _shells = new();

    public int ActiveShellCount => _shells.Count;
    public IReadOnlyList<PlanetaryShell> ActiveShells => _shells;

    /// <summary>Returns true if a local projectile qualifies to promote into planetary tuple flight.</summary>
    public static bool QualifiesForPlanetaryFlight(float massKg, float velocityMps, float travelledMeters) =>
        massKg >= MinShellMassKg && velocityMps >= MinTransitionSpeedMps && travelledMeters >= TransitionDistanceMeters;

    /// <summary>Promotes a local projectile (or spawns a planetary artillery shot directly) into tuple flight.</summary>
    public void Promote(
        in Vector3D<double> position,
        in Vector3D<double> velocity,
        float massKg,
        float diameterMm,
        float dragCoefficient,
        float tntKg,
        int shrapnelCount,
        float shrapnelDamage,
        Entity shooter,
        string ammo,
        Vector3 tracerColor,
        float maxLifetimeSeconds = 180f)
    {
        _shells.Add(new PlanetaryShell
        {
            State = (position, velocity),
            MassKg = MathF.Max(0.1f, massKg),
            DiameterMm = MathF.Max(10f, diameterMm),
            DragCoefficient = MathF.Max(0.05f, dragCoefficient),
            TntKg = MathF.Max(0.05f, tntKg),
            ShrapnelCount = Math.Clamp(shrapnelCount, 0, 96),
            ShrapnelDamage = MathF.Max(10f, shrapnelDamage),
            AgeSeconds = 0f,
            MaxLifetimeSeconds = MathF.Max(5f, maxLifetimeSeconds),
            Shooter = shooter,
            Ammo = ammo,
            TracerColor = tracerColor
        });
    }

    public override void Update(float deltaTime)
    {
        if (_shells.Count == 0 || deltaTime <= 0f || !float.IsFinite(deltaTime)) return;
        double dt = Math.Clamp(deltaTime, 0.0, 0.1);

        for (int i = _shells.Count - 1; i >= 0; i--)
        {
            var shell = _shells[i];
            shell.AgeSeconds += (float)dt;
            if (shell.AgeSeconds >= shell.MaxLifetimeSeconds)
            {
                _shells.RemoveAt(i);
                continue;
            }

            Vector3D<double> prevPos = shell.State.Position;
            Vector3 gVec = _gravity.At(prevPos);
            Vector3D<double> accel = new(gVec.X * GravityScaleMps2, gVec.Y * GravityScaleMps2, gVec.Z * GravityScaleMps2);
            float airDensity = ProjectileMedium.AirDensity(_air.AirAt(prevPos).Pressure);

            StepTuple(ref shell.State, accel, shell.MassKg, shell.DiameterMm, shell.DragCoefficient, airDensity, dt);

            Vector3D<double> delta = shell.State.Position - prevPos;
            double stepLen = delta.Length;
            if (stepLen > 1e-4 && Core.WorldQuery is { } world)
            {
                Vector3 dir = (delta / stepLen).ToFloat();
                if (world.RaycastWorld(prevPos, dir, (float)stepLen, out var hit))
                {
                    Vector3D<double> impactPos = prevPos + (dir * hit.Distance).ToDouble();
                    DetonateShell(in shell, impactPos);
                    _shells.RemoveAt(i);
                    continue;
                }
            }

            // Spawn a short fading re-entry / artillery tracer streak when moving fast in atmosphere
            if (airDensity > 0.05f && stepLen > 1.0)
            {
                var col = shell.TracerColor.LengthSquared() > 1e-4f
                    ? new Vector4(shell.TracerColor.X, shell.TracerColor.Y, shell.TracerColor.Z, 0.9f)
                    : new Vector4(1.0f, 0.72f, 0.30f, 0.9f);
                var tr = _tracers.SpawnTracer(prevPos, shell.State.Position, col, 0.045f, 0.18f);
                if (SkeletonHierarchy.IsAlive(tr) && tr.Has<BulletTracerComponent>())
                    tr.Get<BulletTracerComponent>().Detaching = true;
            }

            _shells[i] = shell;
        }
    }

    /// <summary>
    /// Pure double-precision symplectic integration step for a planetary artillery <c>(Position, Velocity)</c> tuple
    /// under curved planetary gravity and altitude-dependent atmospheric drag (unit-testable).
    /// </summary>
    public static void StepTuple(
        ref (Vector3D<double> Position, Vector3D<double> Velocity) state,
        in Vector3D<double> gravityAccelMps2,
        float massKg,
        float diameterMm,
        float dragCoefficient,
        float airDensityKgM3,
        double dt)
    {
        Vector3D<double> v = state.Velocity + gravityAccelMps2 * dt;

        double speed = v.Length;
        if (speed > 1e-3 && airDensityKgM3 > 1e-5f)
        {
            double radiusM = diameterMm * 0.0005;
            double areaM2 = Math.PI * radiusM * radiusM;
            double dragDecel = 0.5 * airDensityKgM3 * speed * speed * dragCoefficient * areaM2 / Math.Max(0.05, massKg);
            double newSpeed = Math.Max(0.0, speed - dragDecel * dt);
            v *= newSpeed / speed;
        }

        state.Velocity = v;
        state.Position += v * dt;
    }

    private void DetonateShell(in PlanetaryShell shell, in Vector3D<double> impactPos)
    {
        var exp = new ExplosiveComponent
        {
            TntKg = shell.TntKg,
            ShrapnelCount = shell.ShrapnelCount,
            ShrapnelDamage = shell.ShrapnelDamage,
            Owner = shell.Shooter,
            DestroyOnDetonate = false
        };
        _explosives.Detonate(Entity.Null, ref exp, impactPos);
    }
}
