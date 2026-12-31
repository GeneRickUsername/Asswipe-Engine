using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Audio;
using Asswipe.Client.Systems.Maps;
using Asswipe.Client.Systems.Movement;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Network;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>Short-lived expanding fireball flash visual spawned on detonation.</summary>
[NotReplicated]
public struct BlastFlashComponent : IComponent
{
    public float Age;
    public float Duration;
    public float MaxRadius;
}

/// <summary>
/// Steps armed <see cref="ExplosiveComponent"/> timers, handles penetration/impact detonation triggers
/// (including APHE penetration-armed delay fuses), and resolves TNT-equivalent overpressure, ragdoll launch,
/// cover-occluded blast damage, shrapnel rays, audio, and flash visuals.
/// </summary>
public sealed partial class ExplosiveSystem : EntitySystem
{
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private FallSystem _falls = default!;
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private MapBrushSystem _brushes = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -55; // right after FirearmEffectsSystem (-60) and DamageSystem (-56)

    private static readonly QueryDescription Explosives = new QueryDescription().WithAll<ExplosiveComponent, TransformComponent>();
    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<RagdollComponent, TransformComponent>();
    private static readonly QueryDescription Flashes = new QueryDescription().WithAll<BlastFlashComponent, TransformComponent>();

    private readonly List<Entity> _explosiveScratch = new();
    private readonly List<Entity> _bodyScratch = new();
    private readonly List<Entity> _flashScratch = new();

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.1f);
        if (dt <= 0f) return;

        // 1. Step armed fuse timers
        _explosiveScratch.Clear();
        Core.World.Query(in Explosives, (Entity e) => _explosiveScratch.Add(e));
        foreach (var e in _explosiveScratch)
        {
            if (!SkeletonHierarchy.IsAlive(e) || !e.Has<ExplosiveComponent>()) continue;
            ref var exp = ref e.Get<ExplosiveComponent>();
            if (exp.Detonated) continue;
            if ((exp.Trigger & DetonationTrigger.Timer) == 0 || !exp.Armed) continue;
            exp.TimerSeconds -= dt;
            if (exp.TimerSeconds <= 0f)
            {
                var pos = e.Get<TransformComponent>().Position;
                Detonate(e, ref exp, pos);
            }
        }

        // 2. Step visual blast flashes
        _flashScratch.Clear();
        Core.World.Query(in Flashes, (Entity e) => _flashScratch.Add(e));
        foreach (var e in _flashScratch)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            ref var fl = ref e.Get<BlastFlashComponent>();
            fl.Age += dt;
            if (fl.Age >= fl.Duration) { DespawnEntity(e); continue; }
            float u = fl.Age / MathF.Max(1e-4f, fl.Duration);
            float scale = fl.MaxRadius * (0.25f + 0.75f * MathF.Sqrt(u)) * (1f - u * 0.45f);
            ref var t = ref e.Get<TransformComponent>();
            t.Scale = new Vector3(scale);
            t.WorldMatrix = t.LocalMatrix;
        }
    }

    /// <summary>
    /// Called by projectile systems when an entity carrying <see cref="ExplosiveComponent"/> penetrates a surface/body
    /// by <paramref name="depthMeters"/> or stops on impact. Returns true if the explosive detonated immediately.
    /// </summary>
    public bool NotifyPenetration(Entity e, float depthMeters, bool stopped, in Vector3D<double> at)
    {
        if (!SkeletonHierarchy.IsAlive(e) || !e.Has<ExplosiveComponent>()) return false;
        ref var exp = ref e.Get<ExplosiveComponent>();
        if (exp.Detonated) return true;

        exp.PenetratedMeters += MathF.Max(0f, depthMeters);

        // APHE mode: first penetration arms the short delay fuse; detonates immediately if timer <= 0 or penetration limit reached.
        if (exp.FuseOnPenetration && (exp.Trigger & DetonationTrigger.Timer) != 0)
        {
            exp.Armed = true;
            if (exp.TimerSeconds <= 0f)
            {
                Detonate(e, ref exp, at);
                return true;
            }
            if ((exp.Trigger & DetonationTrigger.Penetration) != 0 &&
                exp.PenetrationLimitMeters > 0f && exp.PenetratedMeters >= exp.PenetrationLimitMeters)
            {
                Detonate(e, ref exp, at);
                return true;
            }
            return false;
        }

        if ((exp.Trigger & DetonationTrigger.Penetration) != 0)
        {
            if (stopped || exp.PenetrationLimitMeters <= 0f || exp.PenetratedMeters >= exp.PenetrationLimitMeters)
            {
                Detonate(e, ref exp, at);
                return true;
            }
        }
        return false;
    }

    /// <summary>Immediately detonates <paramref name="source"/> at <paramref name="pos"/> with TNT-equivalent physics.</summary>
    public void Detonate(Entity source, ref ExplosiveComponent exp, in Vector3D<double> pos)
    {
        if (exp.Detonated) return;
        exp.Detonated = true;

        float tntKg = MathF.Max(0.001f, exp.TntKg);
        float radius = TntBlastModel.BlastRadius(tntKg);
        int shrapnelCount = Math.Clamp(exp.ShrapnelCount, 0, 96);
        float shrapnelDmg = MathF.Max(1f, exp.ShrapnelDamage);
        Entity owner = exp.Owner;
        bool destroy = exp.DestroyOnDetonate;

        // 1. Broadcast ExplosionEvent for listeners (network, AI, structural/block damage, camera shake).
        var ev = new ExplosionEvent(source, owner, pos, tntKg, radius, shrapnelCount, shrapnelDmg);
        EventBus.Send(ref ev);

        // 2. Audio & expanding fireball flash.
        float vol = Math.Clamp(0.65f + 0.25f * MathF.Log10(tntKg + 0.2f), 0.5f, 1.0f);
        _sound.PlayAt(pos, "Explosion", vol, TntBlastModel.SoundPitch(tntKg));
        SpawnFlash(pos, Math.Clamp(TntBlastModel.CubeRootYield(tntKg) * 1.4f, 0.5f, 8.0f));

        // 3. Overpressure & blast impulse on all characters within BlastRadius (with cover occlusion).
        _bodyScratch.Clear();
        Core.World.Query(in Bodies, (Entity b) => _bodyScratch.Add(b));
        double rSq = (double)radius * radius;
        foreach (var target in _bodyScratch)
        {
            if (!SkeletonHierarchy.IsAlive(target) || target == source) continue;
            var targetPos = target.Get<TransformComponent>().Position + (CombatMovementSystem.UpOf(target) * 0.95f).ToDouble();
            var delta = targetPos - pos;
            double dSq = delta.LengthSquared;
            if (dSq > rSq) continue;

            float dist = MathF.Max(0.15f, (float)Math.Sqrt(dSq));
            Vector3 dir = (delta / dist).ToFloat();

            // Hard cover cuts direct shockwave overpressure by 80% (diffraction wave remains).
            bool occluded = Core.WorldQuery.RaycastWorld(pos, dir, dist - 0.1f, out _);
            float coverScale = occluded ? 0.20f : 1.0f;

            float kpa = TntBlastModel.OverpressureKpa(tntKg, dist) * coverScale;
            float dmg = TntBlastModel.BlastDamage(kpa);
            float impulse = TntBlastModel.ImpulseNs(tntKg, dist) * coverScale;

            if (dmg > 0.5f)
            {
                var input = new DamageInput
                {
                    Type = DamageType.Blunt,
                    BaseDamage = dmg,
                    MassKg = 10f,
                    VelocityMps = impulse * 0.1f,
                    Direction = dir,
                    IgnoreGuard = true,
                };
                _damage.Strike(target, "chest", input, dir, out _, owner);
            }

            // Strong blast wave launches characters into active flailing ragdolls.
            if (kpa >= 32f && target.Has<CombatMovementComponent>())
            {
                float mass = MathF.Max(40f, target.Get<CombatMovementComponent>().Mass);
                Vector3 up = CombatMovementSystem.UpOf(target);
                float launchSpeed = Math.Clamp(impulse / mass, 2.5f, 22f);
                Vector3 launchVel = Vector3.Normalize(dir + up * 0.42f) * launchSpeed;
                _falls.StartFlail(target, launchVel);
            }
        }

        // 4. Shrapnel / fragmentation rays (Fibonacci sphere distribution, stopped by walls and armor).
        if (shrapnelCount > 0)
        {
            float shrapnelRange = MathF.Min(radius * 2.2f, 45f);
            float golden = MathF.PI * (3f - MathF.Sqrt(5f));
            for (int i = 0; i < shrapnelCount; i++)
            {
                float y = 1f - (i / (float)Math.Max(1, shrapnelCount - 1)) * 2f;
                float r = MathF.Sqrt(MathF.Max(0f, 1f - y * y));
                float theta = golden * i;
                var dir = Vector3.Normalize(new Vector3(MathF.Cos(theta) * r, y, MathF.Sin(theta) * r));
                float maxDist = Core.WorldQuery.RaycastWorld(pos, dir, shrapnelRange, out var wallHit) ? wallHit.Distance : shrapnelRange;
                if (maxDist <= 0.05f) continue;

                var fragInput = new DamageInput
                {
                    Type = DamageType.Ballistic,
                    BaseDamage = shrapnelDmg,
                    VelocityMps = 480f,
                    MassKg = 0.0025f,
                    Direction = dir,
                    IgnoreGuard = true,
                };
                _damage.Fire(pos, dir, fragInput, source, maxDist);
            }
        }

        if (destroy && SkeletonHierarchy.IsAlive(source))
            DespawnEntity(source);
    }

    private void SpawnFlash(in Vector3D<double> pos, float maxRadius)
    {
        uint mesh = _brushes.CubeMesh(new Vector4(1.0f, 0.62f, 0.16f, 1.0f));
        if (mesh == 0) return;
        Core.World.Create(
            new TransformComponent { Position = pos, Rotation = Quaternion.Identity, Scale = new Vector3(maxRadius * 0.25f) },
            new RenderMeshComponent { MeshId = mesh },
            new BlastFlashComponent { Age = 0f, Duration = 0.14f, MaxRadius = maxRadius }
        );
    }
}
