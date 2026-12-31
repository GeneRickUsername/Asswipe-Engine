using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Weapons;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Publish the final muzzle ray for the next trigger and project the reticle along that same ray.
/// </summary>
public sealed class GunAimSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 41; // after the held model is placed
    [Dependency] private WeaponPlacementSystem _weapons = default!;

    [Event]
    public void OnGetMuzzle(ref GetMuzzleEvent ev) => ev.Ray = PresentedMuzzle(ev.Shooter, ev.Item);

    private MuzzleRay PresentedMuzzle(Entity e, Entity item)
    {
        if (!SkeletonHierarchy.IsAlive(item) || !item.Has<WeaponItemComponent>()) return default;
        string id = item.Get<WeaponItemComponent>().Weapon;
        if (Proto.TryIndex<WeaponDefinitionPrototype>(id)?.FindSocket(WeaponSocketKind.Muzzle) is not { } muzzle) return default;
        if (e.Has<FirearmComponent>())
        {
            if (!e.Get<FirearmComponent>().Drawn || !e.Has<FirearmViewComponent>()) return default;
            ref readonly var view = ref e.Get<FirearmViewComponent>();
            // Allow live barrel tracing and point-blank firing while in a close-quarters grapple (Gun-Fu retention).
            bool blockedClose = view.Close > 0f && !ClinchSystem.InClinch(e);
            if ((!view.FollowInitialized && !view.FollowHand) || view.MuzzleRotation.LengthSquared() < 0.5f || view.Item != item || blockedClose) return default;
            return new MuzzleRay(view.MuzzlePosition, Vector3.Transform(Vector3.UnitZ, view.MuzzleRotation));
        }
        // Older props have no parts animator. Read the socket on their final model placement.
        foreach (var p in _weapons.Placed(e))
        {
            if (p.Where != WeaponPlacementSystem.Where.InHand || p.Weapon != id || p.Slot != new WeaponView(e).Current) continue;
            var local = muzzle.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(muzzle.Rotation) : Quaternion.Identity;
            if (p.Mirror) local = WeaponPlacementSystem.FlipX(local);
            return new MuzzleRay(p.ToWorld(muzzle.Position), Vector3.Transform(Vector3.UnitZ, Quaternion.Concatenate(local, p.Rotation)));
        }
        return default;
    }

    private static readonly QueryDescription Guns = new QueryDescription().WithAll<FirearmComponent, FirearmViewComponent, AimComponent, CharacterRigComponent>();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Guns, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            ref var aim = ref e.Get<AimComponent>();
            aim.HasGunTarget = false;
            // Skip continuous reticle raycasts for non-player, non-aiming remote characters.
            bool isPlayer = e.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>()
                && e.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>().PlayerControlled;
            if (!isPlayer && !aim.Aiming) continue;
            var item = new WeaponView(e).Held;
            var muzzle = PresentedMuzzle(e, item);
            if (!muzzle.Valid) continue;
            aim.GunItem = item;
            aim.GunOrigin = muzzle.Origin;
            aim.GunDirection = muzzle.Direction;
            aim.HasGunTarget = true;
            float far = MathF.Max(1f, e.Get<CharacterRigComponent>().AimRange);
            if (Core.WorldQuery.RaycastWorld(aim.GunOrigin, aim.GunDirection, far, out var hit)) far = hit.Distance;
            if (Core.CharacterQuery is { } characters && characters(aim.GunOrigin, aim.GunDirection, far, e, out float at)) far = MathF.Min(far, at);
            aim.GunTarget = aim.GunOrigin + (aim.GunDirection * far).ToDouble();
        }
    }
}
