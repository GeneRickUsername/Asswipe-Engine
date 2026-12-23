using Asswipe.Engine.Extensions;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Systems.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Thrown weapons in flight. CombatActionSystem decides a throw (the windup, the press, the hand emptying); this launches the
/// projectile (<see cref="Launch"/>) and flies it each frame (<see cref="Step"/>, called from CombatActionSystem's update so the
/// order is unchanged): gravity, a thin sweep against characters (a hit goes through DamageSystem) and the world, landing after
/// a hit or its lifetime. The tuning is in <see cref="ThrowConfigComponent"/> on the thrower.
/// </summary>
public sealed class ThrowSystem : EntitySystem
{
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public readonly List<ThrownProjectile> Projectiles = new();
    /// <summary>Recently landed throws (tests, debug).</summary>
    public readonly List<ThrownProjectile> Landed = new();

    public static ThrowConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<ThrowConfigComponent>() ? e.Get<ThrowConfigComponent>() : new ThrowConfigComponent();

    /// <summary>Throws <paramref name="w"/> from <paramref name="e"/>, along its facing; <paramref name="chained"/> throws are faster.</summary>
    public void Launch(Entity e, CombatWeaponPrototype w, bool chained)
    {
        var cfg = Config(e);
        var t = e.Get<TransformComponent>();
        Vector3 facing = Vector3.Transform(Vector3.UnitZ, t.Rotation), up = Vector3.Transform(Vector3.UnitY, t.Rotation);
        float speed = w.ThrowSpeed * (chained ? cfg.ChainedSpeedBonus : 1f);
        bool sharp = w.Sharpness >= cfg.SharpThreshold;
        var input = DamageInput.Melee(DamageType.Throwable, MathF.Max(cfg.MinMassKg, w.Kind == WeaponKind.Throwable ? w.MassKg : w.MassKg * cfg.NonThrowableMassShare), speed, WeaponZones.DamageOf(WeaponZones.StrikeZone(w, null)) * MathF.Max(0f, w.DamageMultiplier), sharp ? MathF.Max(cfg.SharpThreshold, w.Sharpness) : 0f);
        input.IsMelee = false;
        Projectiles.Add(new ThrownProjectile
        {
            Thrower = e,
            Weapon = w.ID,
            Position = t.Position + (up * cfg.ReleaseHeight + facing * cfg.ReleaseForward).ToDouble(),
            Velocity = facing * speed + up * cfg.ReleaseLift,
            Input = input
        });
    }

    /// <summary>Throws belong to the map they were made in.</summary>
    [Event]
    public void OnMapUnloaded(ref MapUnloadedEvent ev)
    {
        Projectiles.Clear();
        Landed.Clear();
    }

    /// <summary>Flies every projectile one frame.</summary>
    public void Step(float dt)
    {
        if (Projectiles.Count == 0 || dt <= 0f) return;
        for (int i = Projectiles.Count - 1; i >= 0; i--)
        {
            var p = Projectiles[i];
            var cfg = Config(p.Thrower);
            p.Age += dt;
            Vector3 up = SkeletonHierarchy.IsAlive(p.Thrower) && p.Thrower.Has<TransformComponent>() ? Vector3.Transform(Vector3.UnitY, p.Thrower.Get<TransformComponent>().Rotation) : Vector3.UnitY;
            p.Velocity -= up * (cfg.Gravity * dt);
            Vector3 step = p.Velocity * dt;
            float len = step.Length();
            if (len < 1e-5f) continue;
            Vector3 dir = step / len;

            bool done = false;
            if (_damage.Raycast(p.Position, dir, len, out var hit, p.Thrower, cfg.SweepRadius))
            {
                var input = p.Input;
                input.VelocityMps = p.Velocity.Length();
                input = input.WithDirection(dir);
                p.Hit = _damage.ApplyHit(hit, input, p.Thrower);
                p.Position = hit.Point;
                done = true;
            }
            else if (_bepu.RaycastWorld(p.Position.ToFloat(), dir, len, out var world))
            {
                p.Position += (dir * world.Distance).ToDouble();
                done = true;
            }
            else p.Position += step.ToDouble();

            if (done || p.Age > cfg.MaxAge)
            {
                Projectiles.RemoveAt(i);
                Landed.Add(p);
                if (Landed.Count > cfg.MaxLanded) Landed.RemoveAt(0);
            }
        }
    }
}
