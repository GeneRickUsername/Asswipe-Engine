using Asswipe.Engine.Extensions;
using System.Numerics;
using Asswipe.Shared.Systems.Wormholes;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.Gravity;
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
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;
    [Dependency] private CombatWeaponrySystem _weaponry = default!;
    [Dependency] private WormholeSystem _wormholes = default!;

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
        input.AddDamage(_weaponry.ModifiersOf(e).Damage);
        Projectiles.Add(new ThrownProjectile
        {
            Thrower = e,
            Weapon = w.ID,
            Position = t.Position + (up * cfg.ReleaseHeight + facing * cfg.ReleaseForward).ToDouble(),
            Velocity = facing * speed + up * cfg.ReleaseLift,
            Input = input
        });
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
            p.Velocity += _gravity.At(p.Position) * (cfg.Gravity * dt) + _gravity.DriftAt(p.Position, p.Velocity) * dt;
            Vector3 step = p.Velocity * dt;
            float len = step.Length();
            if (len < 1e-5f) continue;

            bool done = false;
            foreach (var piece in _wormholes.Along(p.Position, step / len, len))
            {
                Vector3 dir = piece.Direction;
                p.Position = piece.Origin;
                p.Velocity = dir * p.Velocity.Length();
                if (_damage.Raycast(p.Position, dir, piece.Length, out var hit, p.Thrower, cfg.SweepRadius))
                {
                    var input = p.Input;
                    input.VelocityMps = p.Velocity.Length();
                    input = input.WithDirection(dir);
                    p.Hit = _damage.ApplyHit(hit, input, p.Thrower);
                    p.Position = hit.Point;
                    done = true;
                }
                else if (_bepu.RaycastWorld(p.Position, dir, piece.Length, out var world))
                {
                    p.Position += (dir * world.Distance).ToDouble();
                    var struck = new ThrownStruckWorldEvent(p.Position, world.Normal, MathF.Max(0f, -Vector3.Dot(p.Velocity, world.Normal)), p.Input.MassKg);
                    EventBus.Send(ref struck);
                    done = true;
                }
                else
                {
                    p.Position += (dir * piece.Length).ToDouble();
                    p.Velocity = piece.Onward * p.Velocity.Length();
                }
                if (done) break;
            }

            if (done || p.Age > cfg.MaxAge)
            {
                Projectiles.RemoveAt(i);
                Landed.Add(p);
                if (Landed.Count > cfg.MaxLanded) Landed.RemoveAt(0);
            }
        }
    }
}
