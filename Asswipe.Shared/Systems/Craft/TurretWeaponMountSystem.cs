using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Craft;

/// <summary>
/// Drives rotating vehicle turrets (<see cref="TurretRingComponent"/>) and mates genuine editable
/// <see cref="WeaponDefinitionPrototype"/> heavy weapons (e.g. <c>TankGun75mmItem</c>) via their
/// <see cref="WeaponSocketKind.Mount"/> trunnion socket so the barrel projects through the mantlet while
/// the physical breech sits inside the hollow turret crew compartment!
/// </summary>
public sealed class TurretWeaponMountSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -66;

    private static readonly QueryDescription TurretsQuery = new QueryDescription().WithAll<TurretRingComponent, TransformComponent>();
    private readonly List<Entity> _scratch = new();

    /// <summary>Applies gunner traverse/elevation inputs to a turret ring (clamped to physical depression/elevation limits).</summary>
    public static void Slew(ref TurretRingComponent ring, float yawInput, float pitchInput, float dt)
    {
        if (dt <= 0f) return;
        ring.TargetYawDeg = WrapAngleDeg(ring.TargetYawDeg + yawInput * ring.YawSpeedDegPerSec * dt);
        ring.TargetPitchDeg = Math.Clamp(ring.TargetPitchDeg + pitchInput * ring.PitchSpeedDegPerSec * dt, ring.MinPitchDeg, ring.MaxPitchDeg);
        StepAngles(ref ring, dt);
    }

    public static void StepAngles(ref TurretRingComponent ring, float dt)
    {
        if (dt <= 0f) return;
        float yawDiff = WrapAngleDeg(ring.TargetYawDeg - ring.YawDeg);
        float maxYaw = MathF.Max(1f, ring.YawSpeedDegPerSec) * dt;
        ring.YawDeg = WrapAngleDeg(ring.YawDeg + Math.Clamp(yawDiff, -maxYaw, maxYaw));

        float clampedTargetPitch = Math.Clamp(ring.TargetPitchDeg, ring.MinPitchDeg, ring.MaxPitchDeg);
        float pitchDiff = clampedTargetPitch - ring.PitchDeg;
        float maxPitch = MathF.Max(1f, ring.PitchSpeedDegPerSec) * dt;
        ring.PitchDeg = Math.Clamp(ring.PitchDeg + Math.Clamp(pitchDiff, -maxPitch, maxPitch), ring.MinPitchDeg, ring.MaxPitchDeg);

        if (ring.RecoilOffsetMeters > 0f)
            ring.RecoilOffsetMeters = MathF.Max(0f, ring.RecoilOffsetMeters - 0.85f * dt);
    }

    /// <summary>Computes the exact world position &amp; rotation of a mounted weapon aligned to a turret's trunnion via its Mount socket.</summary>
    public static void ComputeMountedWeaponPose(
        Vector3D<double> turretPos,
        Quaternion turretRot,
        in TurretRingComponent ring,
        Vector3 weaponMountSocketLocal,
        out Vector3D<double> weaponPos,
        out Quaternion weaponRot)
    {
        float pitchRad = -ring.PitchDeg * (MathF.PI / 180f); // +PitchDeg elevates muzzle (+Y) around +X
        Quaternion pitchQ = Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitchRad);
        weaponRot = Quaternion.Normalize(turretRot * pitchQ);

        Vector3 trunnionWorldOff = Vector3.Transform(ring.TrunnionLocalOffset, turretRot);
        Vector3 recoilBack = Vector3.Transform(new Vector3(0f, 0f, -ring.RecoilOffsetMeters), weaponRot);
        Vector3 socketWorldOff = Vector3.Transform(weaponMountSocketLocal, weaponRot);

        weaponPos = turretPos + (trunnionWorldOff + recoilBack - socketWorldOff).ToDouble();
    }

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in TurretsQuery, (Entity e) => _scratch.Add(e));

        foreach (var turret in _scratch)
        {
            if (!turret.IsAlive() || !turret.Has<TurretRingComponent>() || !turret.Has<TransformComponent>()) continue;
            ref var ring = ref turret.Get<TurretRingComponent>();
            StepAngles(ref ring, deltaTime);

            ref var tf = ref turret.Get<TransformComponent>();
            Quaternion baseRot = Quaternion.Identity;
            if (ring.ParentHull != Entity.Null && ring.ParentHull.IsAlive() && ring.ParentHull.Has<TransformComponent>())
            {
                var pt = ring.ParentHull.Get<TransformComponent>();
                baseRot = pt.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(pt.Rotation) : Quaternion.Identity;
                tf.Position = pt.Position + Vector3.Transform(ring.RingLocalPosition, baseRot).ToDouble();
            }
            else if (tf.Rotation.LengthSquared() > 1e-8f)
            {
                // Standalone turret rotates cleanly in place around world Y
                baseRot = Quaternion.Identity;
            }

            Quaternion yawQ = Quaternion.CreateFromAxisAngle(Vector3.UnitY, ring.YawDeg * (MathF.PI / 180f));
            tf.Rotation = Quaternion.Normalize(baseRot * yawQ);
            tf.WorldMatrix = tf.LocalMatrix;

            EnsureAndAlignMountedWeapon(turret, ref ring, tf.Position, tf.Rotation);
        }
    }

    private void EnsureAndAlignMountedWeapon(Entity turret, ref TurretRingComponent ring, Vector3D<double> turretPos, Quaternion turretRot)
    {
        if (string.IsNullOrWhiteSpace(ring.MountedWeaponProto)) return;

        if ((ring.MountedWeaponEntity == Entity.Null || !ring.MountedWeaponEntity.IsAlive())
            && Proto.HasEntityPrototype(ring.MountedWeaponProto))
        {
            var weapon = Proto.SpawnFromPrototype(ring.MountedWeaponProto);
            if (weapon.IsAlive())
            {
                Vector3 mountLocal = Vector3.Zero;
                Quaternion mountRot = Quaternion.Identity;
                if (weapon.Has<WeaponItemComponent>() && Proto.TryIndex<WeaponDefinitionPrototype>(weapon.Get<WeaponItemComponent>().Weapon) is { } def)
                {
                    if (def.FindSocket(WeaponSocketKind.Mount) is { } sock)
                    {
                        mountLocal = sock.Position;
                        mountRot = sock.Rotation.LengthSquared() > 1e-6f ? Quaternion.Normalize(sock.Rotation) : Quaternion.Identity;
                    }
                }
                AddComponent(weapon, new TurretMountedWeaponComponent
                {
                    TurretEntity = turret,
                    MountSocketLocalPos = mountLocal,
                    MountSocketLocalRot = mountRot
                });
                ring.MountedWeaponEntity = weapon;
            }
        }

        if (ring.MountedWeaponEntity != Entity.Null && ring.MountedWeaponEntity.IsAlive() && ring.MountedWeaponEntity.Has<TransformComponent>())
        {
            var mountPos = ring.MountedWeaponEntity.Has<TurretMountedWeaponComponent>()
                ? ring.MountedWeaponEntity.Get<TurretMountedWeaponComponent>().MountSocketLocalPos
                : Vector3.Zero;

            ComputeMountedWeaponPose(turretPos, turretRot, in ring, mountPos, out var wPos, out var wRot);
            ref var wt = ref ring.MountedWeaponEntity.Get<TransformComponent>();
            wt.Position = wPos;
            wt.Rotation = wRot;
            wt.WorldMatrix = wt.LocalMatrix;
        }
    }

    private static float WrapAngleDeg(float deg)
    {
        float r = (deg + 180f) % 360f;
        return r < 0f ? r + 180f : r - 180f;
    }
}
