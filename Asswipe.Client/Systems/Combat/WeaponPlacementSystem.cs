using System.Numerics;
using Arch.Core.Extensions;
using Silk.NET.Maths;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

using Asswipe.Client.Systems.Inventory.CloseLook;

namespace Asswipe.Client.Systems.Combat;

/// <summary>Places the actual inventory item and publishes its world sockets to combat and inspection.</summary>
public sealed class WeaponPlacementSystem : EntitySystem
{
    [Dependency] private HolsterSystem _holsters = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private Asswipe.Systems.Physics.RagdollSystem _ragdolls = default!;
    [Dependency] private Asswipe.Client.Systems.Animation.AnimationEvaluationSystem _animation = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 40;

    /// <summary>Index used for the offhand in <see cref="Placed"/>.</summary>
    public const int OffhandSlot = -2;

    public enum Where : byte { Hidden, InHand, InOffhand, Holstered }

    /// <summary>Where each shown weapon is this frame.</summary>
    public readonly record struct Placement(int Slot, string Weapon, Where Where, Vector3D<double> Position, Quaternion Rotation, bool Mirror = false)
    {
        /// <summary>A point of the weapon's own frame in the world. In a left hand the weapon is the reflection of the right-handed
        /// one across its plane of symmetry (x flipped), so its locations flip with it.</summary>
        public Vector3D<double> ToWorld(Vector3 local) => Position + Vector3.Transform(Mirror ? FlipX(local) : local, Rotation).ToDouble();
    }

    /// <summary>A location reflected across the plane of symmetry (x → −x).</summary>
    public static Vector3 FlipX(Vector3 v) => new(-v.X, v.Y, v.Z);
    /// <summary>A rotation reflected across the plane of symmetry: (x, −y, −z, w).</summary>
    public static Quaternion FlipX(Quaternion q) => new(q.X, -q.Y, -q.Z, q.W);

    private readonly QueryDescription _query = new QueryDescription().WithAll<NaturalWeaponsComponent, TransformComponent>();
    private readonly List<Entity> _entities = new();
    private readonly Dictionary<(Entity Rig, int Slot), Entity> _drawn = new();
    private readonly Dictionary<Entity, List<(int Slot, Entity Item)>> _cachedDrawn = new();
    private readonly Dictionary<Entity, uint> _lastRagdollVersion = new();
    private readonly HashSet<Entity> _visible = new();
    private readonly List<Entity> _stale = new();
    private static readonly QueryDescription Models = new QueryDescription().WithAll<WeaponItemComponent, WeaponModelComponent, TransformComponent>();
    private readonly Dictionary<Entity, List<BlockRailWorld>> _rails = new();
    private readonly Dictionary<Entity, List<Placement>> _placed = new();
    private readonly QueryDescription _floorQuery = new QueryDescription().WithAll<FloorItemComponent, WeaponItemComponent, TransformComponent>();
    private readonly List<Entity> _floor = new();
    private readonly List<Placement> _floorPlaced = new();
    private readonly List<(Entity Container, int Slot, Entity Item)> _stored = new();

    public IReadOnlyList<Placement> Placed(Entity rig) => _placed.TryGetValue(rig, out var l) ? l : Array.Empty<Placement>();

    public IReadOnlyList<Entity> Drawn(Entity rig, int slot) =>
        _drawn.TryGetValue((rig, slot), out var item) ? [item] : [];

    /// <summary>Block rails of the weapons this character is guarding with (hand and offhand), in world space.</summary>
    public List<BlockRailWorld>? Rails(Entity rig) => _rails.TryGetValue(rig, out var l) && l.Count > 0 ? l : null;

    public override void Update(float deltaTime)
    {
        _visible.Clear();
        _drawn.Clear();
        _entities.Clear();
        Core.World.Query(in _query, (Entity e) => _entities.Add(e));
        foreach (var e in _entities)
            if (SkeletonHierarchy.IsAlive(e)) Show(e);

        // Weapons lying on the floor are drawn where they lie (the item entity is the model's owner, slot 0).
        _floor.Clear();
        Core.World.Query(in _floorQuery, (Entity it) => _floor.Add(it));
        foreach (var it in _floor)
        {
            if (!SkeletonHierarchy.IsAlive(it)) continue;
            var id = it.Get<WeaponItemComponent>().Weapon;
            var def = string.IsNullOrEmpty(id) ? null : Proto.TryIndex<WeaponDefinitionPrototype>(id);
            if (def == null) continue;
            var grip = def.FindSocket(WeaponSocketKind.Grip);
            Quaternion gripRot = grip?.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(grip!.Rotation) : Quaternion.Identity;
            // Flat on whatever it lies on, preserving the dropped weapon's actual yaw heading around the surface normal!
            Vector3 up = it.Get<FloorItemComponent>().To.Up;
            Quaternion tilt = up.LengthSquared() > 0.5f ? Upright.Tilt(up) : Quaternion.Identity;
            Vector3 surfUp = up.LengthSquared() > 0.5f ? Vector3.Normalize(up) : Vector3.UnitY;
            var itemRot = it.Get<TransformComponent>().Rotation;
            if (itemRot.LengthSquared() > 1e-8f) itemRot = Quaternion.Normalize(itemRot);
            else itemRot = Quaternion.Identity;
            Vector3 fwd = Vector3.Transform(Vector3.UnitZ, itemRot);
            Vector3 flatFwd = fwd - surfUp * Vector3.Dot(fwd, surfUp);
            Quaternion yawRot = Quaternion.Identity;
            if (flatFwd.LengthSquared() > 1e-4f)
            {
                Vector3 baseFwd = Vector3.Transform(Vector3.UnitZ, tilt);
                baseFwd = Vector3.Normalize(baseFwd - surfUp * Vector3.Dot(baseFwd, surfUp));
                flatFwd = Vector3.Normalize(flatFwd);
                float cosA = Math.Clamp(Vector3.Dot(baseFwd, flatFwd), -1f, 1f);
                float sinA = Vector3.Dot(surfUp, Vector3.Cross(baseFwd, flatFwd));
                yawRot = Quaternion.CreateFromAxisAngle(surfUp, MathF.Atan2(sinA, cosA));
            }
            Quaternion lies = Quaternion.Normalize(Quaternion.Concatenate(tilt, yawRot));
            var at = it.Get<TransformComponent>().Position + Vector3.Transform(Vector3.UnitY * 0.03f + (grip?.Position ?? Vector3.Zero), lies).ToDouble();
            Place(it, 0, def, at, Quaternion.Normalize(Quaternion.Concatenate(gripRot, lies)), Where.Holstered, _floorPlaced);
        }
        // So are weapons on a belt that nobody wears.
        LooseContainerSystem.Collect(Core.World, _stored);
        foreach (var (container, slot, it) in _stored)
        {
            if (!it.Has<WeaponItemComponent>() || Proto.TryIndex<WeaponDefinitionPrototype>(it.Get<WeaponItemComponent>().Weapon) is not { } def ||
                !_inventory.TryContentWorld(container, slot, out var at, out var turn)) continue;
            Place(it, 0, def, at, HandSockets.Stowed(def, turn), Where.Holstered, _floorPlaced);
        }
        _floorPlaced.Clear();

        // Storage can hide an item but never owns its mesh lifetime.
        Core.World.Query(in Models, (Entity item, ref WeaponModelComponent model, ref TransformComponent transform) =>
        {
            if (_visible.Contains(item)) return;
            transform.WorldMatrix = Matrix4X4.CreateScale(0d);
            model.Owner = Entity.Null;
        });
        _stale.Clear();
        foreach (var rig in _placed.Keys)
            if (!SkeletonHierarchy.IsAlive(rig)) _stale.Add(rig);
        foreach (var rig in _stale) { _rails.Remove(rig); _placed.Remove(rig); _cachedDrawn.Remove(rig); _lastRagdollVersion.Remove(rig); }
    }

    private void Show(Entity e)
    {
        // Fast path: sleeping/writeback-skipped ragdolls or distant deferred/staggered AI rigs keep their existing placed weapons without walking skeletons.
        // CRITICAL: if a ragdoll wrote back new bone transforms (including its final resting pose on death!), ALWAYS re-place
        // its weapons so they never stay frozen in mid-air from when the character was still standing.
        uint ragdollVersion = _ragdolls.WritebackVersionOf(e);
        bool ragdollMoved = ragdollVersion != 0u && (!_lastRagdollVersion.TryGetValue(e, out uint seenVer) || seenVer != ragdollVersion);
        bool isRagdolling = e.Has<Asswipe.Shared.Components.Physics.RagdollComponent>() &&
            e.Get<Asswipe.Shared.Components.Physics.RagdollComponent>().Mode != Asswipe.Shared.Components.Physics.RagdollMode.Animated;
        bool skipThisFrame = !ragdollMoved && _ragdolls.IsWritebackSkipped(e);
        if (!skipThisFrame && !ragdollMoved && !isRagdolling && _entities.Count > 32 && !e.Has<StartingWeaponComponent>() && e.Has<TransformComponent>())
        {
            var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
            if (eye != default)
            {
                double d2 = (e.Get<TransformComponent>().Position - eye).LengthSquared;
                if (d2 > 6.0 * 6.0 && _animation.ReusePalette(e))
                    skipThisFrame = true;
                else if (d2 > 14.0 * 14.0)
                {
                    int stride = d2 > 28.0 * 28.0 ? 4 : 2;
                    skipThisFrame = (((uint)e.Id + Timing.CurFrame) % (uint)stride) != 0u;
                }
            }
        }
        if (skipThisFrame && _cachedDrawn.TryGetValue(e, out var cached))
        {
            bool cacheValid = true;
            for (int ci = 0; ci < cached.Count; ci++)
            {
                var (_, cItem) = cached[ci];
                if (!SkeletonHierarchy.IsAlive(cItem) || (cItem.Has<WeaponModelComponent>() && cItem.Get<WeaponModelComponent>().Owner != e))
                {
                    cacheValid = false;
                    break;
                }
            }
            if (cacheValid)
            {
                for (int ci = 0; ci < cached.Count; ci++)
                {
                    var (cSlot, cItem) = cached[ci];
                    _drawn[(e, cSlot)] = cItem;
                    _visible.Add(cItem);
                }
                return;
            }
        }
        if (ragdollVersion != 0u) _lastRagdollVersion[e] = ragdollVersion;
        var weapons = new WeaponView(e);
        if (!_rails.TryGetValue(e, out var rails)) _rails[e] = rails = new List<BlockRailWorld>();
        if (!_placed.TryGetValue(e, out var placed)) _placed[e] = placed = new List<Placement>();
        if (!_cachedDrawn.TryGetValue(e, out var rigDrawn)) _cachedDrawn[e] = rigDrawn = new List<(int, Entity)>();
        rails.Clear();
        placed.Clear();
        rigDrawn.Clear();

        var frame = PoseAuthoring.GetRigFrame(e);
        int held = _holsters.HeldSlot(e);
        var holster = e.Has<HolsterComponent>() ? e.Get<HolsterComponent>() : default;
        bool firearmDrawn = (e.Has<FirearmComponent>() && e.Get<FirearmComponent>().Drawn)
            || (e.Has<FirearmViewComponent>() && e.Get<FirearmViewComponent>().AiAiming);

        for (int i = 0; i < weapons.Count; i++)
        {
            string? id = weapons.IdAt(i);
            var weapon = id != null ? Proto.TryIndex<CombatWeaponPrototype>(id) : null;
            var def = id != null ? Proto.TryIndex<WeaponDefinitionPrototype>(id) : null;
            if (def == null || weapon == null) continue;

            bool thrown = weapons.ThrownAt(i);
            bool emptyStack = weapon.Count > 0 && weapons.ItemAt(i) != null && weapons.AmmoAt(i) <= 0;
            if (thrown || emptyStack) continue;

            if (i != held && i != weapons.Current && weapons.ItemAt(i) is { } item &&
                SkeletonHierarchy.TryGetParent(item, out var hand) && hand.Has<Asswipe.Shared.Components.Hands.HandComponent>() &&
                hand.Has<Asswipe.Shared.Components.Bones.BoneComponent>() &&
                HandSockets.TryWorld(e, hand.Get<Asswipe.Shared.Components.Bones.BoneComponent>().BoneName, GripHand(def), out var pos, out var rot))
            {
                bool left = hand.Get<Asswipe.Shared.Components.Hands.HandComponent>().Left;
                Place(e, i, def, pos, rot, Where.InOffhand, placed, left);
                AddRails(def, pos, rot, rails, left);
                continue;
            }
            if (i == held)
            {
                // Generic procedural weapon handling override (ADS / LowReady / HighReady / PatrolSlingHang / BackSling / Loop-Throw):
                // places the real 3D weapon directly at the solved character-space pose so hands, sights, and 2-point sling stay 100% locked!
                if (e.Has<WeaponHandlingComponent>() && e.Get<WeaponHandlingComponent>() is { HasSolvedWeaponPose: true } wh)
                {
                    bool whMirror = !wh.PreviewOverride && NaturalWeaponsComponent.WieldsLeft(e);
                    ref readonly var rt = ref e.Get<TransformComponent>();
                    Quaternion rigRot = rt.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(rt.Rotation) : Quaternion.Identity;
                    Vector3D<double> wOrigin = rt.Position + Vector3.Transform(wh.SolvedWeaponPosChar, rigRot).ToDouble();
                    Quaternion wRot = Quaternion.Normalize(Quaternion.Concatenate(wh.SolvedWeaponRotChar, rigRot));

                    var gSock = def.FindSocket(WeaponSocketKind.Grip);
                    Quaternion gLocalRot = gSock?.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(gSock!.Rotation) : Quaternion.Identity;
                    Vector3 gLocalPos = gSock?.Position ?? Vector3.Zero;
                    if (whMirror) { gLocalRot = FlipX(gLocalRot); gLocalPos = FlipX(gLocalPos); }
                    Vector3D<double> gWorldPos = wOrigin + Vector3.Transform(gLocalPos, wRot).ToDouble();
                    Quaternion gWorldRot = Quaternion.Normalize(Quaternion.Concatenate(gLocalRot, wRot));
                    var placeWhere = wh.WeaponInHands ? Where.InHand : Where.Holstered;
                    Place(e, i, def, gWorldPos, gWorldRot, placeWhere, placed, whMirror);
                    AddRails(def, gWorldPos, gWorldRot, rails, whMirror);
                    continue;
                }

                // The same parent hand and socket drive every held item, including firearms.
                string bone = NaturalWeaponsComponent.HandBoneOf(e, def.HandBone);
                bool lefty = NaturalWeaponsComponent.WieldsLeft(e);
                if (weapons.ItemAt(i) is { } active && SkeletonHierarchy.TryGetParent(active, out var holder) &&
                    holder.Has<Asswipe.Shared.Components.Hands.HandComponent>() && holder.Has<Asswipe.Shared.Components.Bones.BoneComponent>())
                {
                    bone = holder.Get<Asswipe.Shared.Components.Bones.BoneComponent>().BoneName;
                    lefty = holder.Get<Asswipe.Shared.Components.Hands.HandComponent>().Left;
                }
                if (!HandSockets.TryWorld(e, bone, GripHand(def), out var hp, out var hr))
                {
                    if (weapon.Kind == WeaponKind.Firearm && e.Has<FirearmViewComponent>())
                    {
                        ref var missing = ref e.Get<FirearmViewComponent>();
                        missing.FollowInitialized = false;
                        missing.MuzzleRotation = default;
                    }
                    continue;
                }
                else
                {
                    if (weapon.Kind == WeaponKind.Firearm && firearmDrawn)
                    {
                        if (e.Has<FirearmViewComponent>() && e.Get<FirearmViewComponent>() is var view &&
                            view.Item == weapons.Held && (view.FollowHand || view.FollowInitialized))
                            FirearmViewSystem.AnchorToHand(e, def, hp, hr, lefty);
                        if (!HasSkeleton(def) && string.IsNullOrWhiteSpace(def.Model)) continue;
                    }
                    Place(e, i, def, hp, hr, Where.InHand, placed, lefty);
                    AddRails(def, hp, hr, rails, lefty);
                    continue;
                }
            }

            var stored = weapons.ItemAt(i);
            HolsterSlot? socket = null;
            if (holster.Slots != null)
            {
                for (int si = 0; si < holster.Slots.Count; si++)
                    if (holster.Slots[si].Storage.Item == stored) { socket = holster.Slots[si]; break; }
            }
            if (socket == null && i == weapons.Current && holster.Slots != null)
                socket = WeaponGripSystem.Destination(holster.Slots, weapon, null);
            if (socket != null && HolsterSystem.TryHolsterWorld(e, frame, socket, out var sp, out var sr))
                Place(e, i, def, sp, HandSockets.Stowed(def, sr), Where.Holstered, placed);
        }

    }

    internal const float BayonetLength = 0.22f;

    internal static Entity MountedBlade(Entity gun)
    {
        if (SkeletonHierarchy.IsAlive(gun) && gun.Has<ChildrenComponent>() &&
            gun.Get<ChildrenComponent>().Entities is { } children)
            foreach (var child in children)
                if (SkeletonHierarchy.IsAlive(child) && child.Has<BayonetComponent>()) return child;
        return Entity.Null;
    }

    internal static Entity MountedAttachment(Entity gun, string socketName)
    {
        if (SkeletonHierarchy.IsAlive(gun) && gun.Has<ChildrenComponent>() &&
            gun.Get<ChildrenComponent>().Entities is { } children)
            foreach (var child in children)
                if (SkeletonHierarchy.IsAlive(child) && child.Has<WeaponAttachmentComponent>() &&
                    string.Equals(child.Get<WeaponAttachmentComponent>().Socket, socketName, StringComparison.OrdinalIgnoreCase))
                    return child;
        return Entity.Null;
    }

    internal static bool TryGetAttachment(Entity gun, WeaponAttachmentKind kind, out WeaponAttachmentComponent attachment)
    {
        attachment = default;
        if (!TryGetAttachmentEntity(gun, kind, out var child)) return false;
        attachment = child.Get<WeaponAttachmentComponent>();
        return true;
    }

    internal static bool TryGetAttachmentEntity(Entity gun, WeaponAttachmentKind kind, out Entity attachmentEntity)
    {
        attachmentEntity = Entity.Null;
        if (!SkeletonHierarchy.IsAlive(gun) || !gun.Has<ChildrenComponent>() ||
            gun.Get<ChildrenComponent>().Entities is not { } children) return false;
        foreach (var child in children)
        {
            if (SkeletonHierarchy.IsAlive(child) && child.Has<WeaponAttachmentComponent>())
            {
                if (child.Get<WeaponAttachmentComponent>().Kind == kind)
                {
                    attachmentEntity = child;
                    return true;
                }
            }
        }
        return false;
    }

    internal static WeaponSocketDefinition? Mount(WeaponDefinitionPrototype def) =>
        def.Sockets.FirstOrDefault(s => s.Kind == WeaponSocketKind.Attachment && s.Name == "Bayonet");

    internal static bool HasBlade(Entity rig, int slot, out Entity blade)
    {
        var item = rig.Has<NaturalWeaponsComponent>() ? slot >= 0 ? new WeaponView(rig).ItemAt(slot) ?? Entity.Null : Entity.Null : rig;
        blade = MountedBlade(item);
        return blade != Entity.Null;
    }

    private void Place(Entity rig, int slot, WeaponDefinitionPrototype def, in Vector3D<double> gripPos, Quaternion gripRot, Where where, List<Placement> placed, bool mirror = false)
    {
        var grip = def.FindSocket(WeaponSocketKind.Grip);
        Quaternion gripLocalRot = grip?.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(grip!.Rotation) : Quaternion.Identity;
        if (mirror) gripLocalRot = FlipX(gripLocalRot);
        Vector3 gripLocalPos = mirror ? FlipX(grip?.Position ?? Vector3.Zero) : grip?.Position ?? Vector3.Zero;
        // gripWorld = gripLocal then weaponWorld  =>  weaponWorld = inverse(gripLocal) then gripWorld.
        Quaternion rot = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(gripLocalRot), gripRot));
        var origin = gripPos - Vector3.Transform(gripLocalPos, rot).ToDouble();

        if (Mount(def) is { } mount && HasBlade(rig, slot, out var blade))
        {
            var center = mount.Position + Vector3.UnitZ * (BayonetLength / 2);
            ref var transform = ref blade.Get<TransformComponent>();
            transform.Position = center.ToDouble();
            transform.Rotation = Quaternion.Identity;
            var world = transform;
            world.Position = origin + Vector3.Transform(mirror ? FlipX(center) : center, rot).ToDouble();
            world.Rotation = rot;
            transform.WorldMatrix = world.LocalMatrix;
        }
        var item = rig.Has<NaturalWeaponsComponent>() ? new WeaponView(rig).ItemAt(slot) ?? Entity.Null : rig;
        if (!SkeletonHierarchy.IsAlive(item)) return;

        // Place all modular WeaponAttachmentComponent children (suppressors, scopes, slings) on their sockets.
        if (item.Has<ChildrenComponent>() && item.Get<ChildrenComponent>().Entities is { } attachedChildren)
        {
            foreach (var child in attachedChildren)
            {
                if (!SkeletonHierarchy.IsAlive(child) || !child.Has<WeaponAttachmentComponent>() || !child.Has<TransformComponent>()) continue;
                var att = child.Get<WeaponAttachmentComponent>();
                WeaponSocketDefinition? sock = null;
                for (int si = 0; si < def.Sockets.Count; si++)
                    if (string.Equals(def.Sockets[si].Name, att.Socket, StringComparison.OrdinalIgnoreCase)) { sock = def.Sockets[si]; break; }
                if (sock == null) continue;
                Vector3 localPos = sock.Position + att.Offset;
                Quaternion sockRot = sock.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(sock.Rotation) : Quaternion.Identity;
                Quaternion attRot = att.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(att.Rotation) : Quaternion.Identity;
                Quaternion localRot = Quaternion.Normalize(Quaternion.Concatenate(attRot, sockRot));
                ref var ct = ref child.Get<TransformComponent>();
                ct.Position = localPos.ToDouble();
                ct.Rotation = localRot;
                // When a RifleSling attachment is mounted on a carried rifle, WeaponSlingSystem renders the live 2-point
                // dynamic strap between SlingFront and SlingRear, so hide the compact folded pickup mesh until detached!
                if (att.Kind == WeaponAttachmentKind.Sling && rig != item)
                {
                    ct.Scale = Vector3.Zero;
                    ct.WorldMatrix = Matrix4X4.CreateScale(0d);
                    continue;
                }
                if (ct.Scale.LengthSquared() < 1e-4f) ct.Scale = Vector3.One;
                var cw = ct;
                cw.Position = origin + Vector3.Transform(mirror ? FlipX(localPos) : localPos, rot).ToDouble();
                cw.Rotation = Quaternion.Normalize(Quaternion.Concatenate(localRot, rot));
                ct.WorldMatrix = cw.LocalMatrix;
            }
        }
        placed.Add(new Placement(slot, def.ID, where, origin, rot, mirror));
        if (!HasSkeleton(def) && string.IsNullOrWhiteSpace(def.Model)) return;
        BindItem(rig, item, def);
        _drawn[(rig, slot)] = item;
        if (_cachedDrawn.TryGetValue(rig, out var rigCache)) rigCache.Add((slot, item));
        _visible.Add(item);
        var modelRot = def.ModelRotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(def.ModelRotation) : Quaternion.Identity;
        var model = new TransformComponent
        {
            Position = origin + Vector3.Transform(mirror ? FlipX(def.ModelPosition) : def.ModelPosition, rot).ToDouble(),
            Rotation = Quaternion.Normalize(rot * (mirror ? FlipX(modelRot) : modelRot)),
            Scale = def.ModelScale
        };
        ref var t = ref item.Get<TransformComponent>();
        if (SkeletonHierarchy.TryGetParent(item, out var hand) && hand.Has<Asswipe.Shared.Components.Hands.HandComponent>())
        {
            var handWorld = hand.Get<TransformComponent>().WorldMatrix;
            if (handWorld.M44 == 0.0) handWorld = SkeletonHierarchy.ComputeWorldMatrix(hand);
            var inverse = Quaternion.Inverse(Asswipe.Shared.Physics.BoneColliderMath.ExtractRotation(handWorld));
            var palm = handWorld.GetTranslation();
            t.Position = Vector3.Transform((model.Position - palm).ToFloat(), inverse).ToDouble();
            t.Rotation = Quaternion.Normalize(inverse * model.Rotation);
            t.Scale = model.Scale;
            t.WorldMatrix = model.LocalMatrix;
        }
        else t.WorldMatrix = model.LocalMatrix; // leave the floor or inventory anchor intact
    }

    private void BindItem(Entity owner, Entity item, WeaponDefinitionPrototype def)
    {
        if (!item.Has<TransformComponent>()) AddComponent(item, new TransformComponent());
        if (!item.Has<WeaponModelComponent>())
        {
            AddComponent(item, new WeaponModelComponent { Weapon = def.ID, Item = item });
            if (!item.Has<LoadMeshComponent>())
                AddComponent(item, new LoadMeshComponent { MeshPath = HasSkeleton(def) ? def.Skeleton : def.Model });
            if (def.Materials.Count > 0 && !item.Has<MaterialComponent>())
                AddComponent(item, new MaterialComponent { Slots = def.Materials.ToList() });
        }
        item.Get<WeaponModelComponent>().Owner = owner == item ? Entity.Null : owner;
    }

    private static void AddRails(WeaponDefinitionPrototype def, in Vector3D<double> gripPos, Quaternion gripRot, List<BlockRailWorld> into, bool mirror = false)
    {
        var grip = def.FindSocket(WeaponSocketKind.Grip);
        Quaternion gripLocalRot = grip?.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(grip!.Rotation) : Quaternion.Identity;
        if (mirror) gripLocalRot = FlipX(gripLocalRot);
        Quaternion rot = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(gripLocalRot), gripRot));
        var origin = gripPos - Vector3.Transform(mirror ? FlipX(grip?.Position ?? Vector3.Zero) : grip?.Position ?? Vector3.Zero, rot).ToDouble();
        foreach (var r in def.BlockRails)
            into.Add(new BlockRailWorld
            {
                Name = def.ID + "/" + r.Name,
                A = origin + Vector3.Transform(mirror ? FlipX(r.Start) : r.Start, rot).ToDouble(),
                B = origin + Vector3.Transform(mirror ? FlipX(r.End) : r.End, rot).ToDouble(),
                Radius = r.Radius,
                Absorb = r.Absorb,
                CanParry = r.CanParry,
            });
    }

    internal static bool HasSkeleton(WeaponDefinitionPrototype def) => def.Skeleton.Length > 0;
    private static string GripHand(WeaponDefinitionPrototype def) => def.FindSocket(WeaponSocketKind.Grip)?.Hand ?? string.Empty;
}
