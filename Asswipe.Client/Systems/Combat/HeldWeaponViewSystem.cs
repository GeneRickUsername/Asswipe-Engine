using System.Numerics;
using Arch.Core.Extensions;
using Silk.NET.Maths;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Client.Systems.Maps;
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

/// <summary>
/// Shows every carried weapon that has a <see cref="WeaponDefinitionPrototype"/>, as its model (a mesh file, when the
/// definition names one) or else built from its box parts: the one in the drawing hand at that hand's grip socket (after IK has solved), the offhand shield on the other hand, and the rest in
/// their holster slots. A drawn firearm is left to FirearmViewSystem, which animates its slide and magazine; holstered,
/// it shows here. It also keeps each character's block rails in world space for DamageSystem.
/// PostPhysics / 40: after FABRIKSolverSystem (0), so the weapon sits where the hand ended up this frame.
/// </summary>
public sealed class HeldWeaponViewSystem : EntitySystem
{
    [Dependency] private MapBrushSystem _brushes = default!;
    [Dependency] private HolsterSystem _holsters = default!;
    [Dependency] private InventorySystem _inventory = default!;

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
    private readonly Dictionary<(Entity Rig, int Slot), (string Def, List<Entity> Parts)> _models = new();
    private readonly Dictionary<Entity, List<BlockRailWorld>> _rails = new();
    private readonly Dictionary<Entity, List<Placement>> _placed = new();
    private readonly List<(Entity, int)> _stale = new();
    private readonly QueryDescription _floorQuery = new QueryDescription().WithAll<FloorItemComponent, WeaponItemComponent, TransformComponent>();
    private readonly List<Entity> _floor = new();
    private readonly List<Placement> _floorPlaced = new();
    private readonly List<(Entity Container, int Slot, Entity Item)> _stored = new();

    public IReadOnlyList<Placement> Placed(Entity rig) => _placed.TryGetValue(rig, out var l) ? l : Array.Empty<Placement>();

    /// <summary>Entities drawing the weapon in weapon view slot <paramref name="slot"/> (one per box part, or the one model).</summary>
    public IReadOnlyList<Entity> Drawn(Entity rig, int slot) =>
        _models.TryGetValue((rig, slot), out var m) ? m.Parts : Array.Empty<Entity>();

    /// <summary>Block rails of the weapons this character is guarding with (hand and offhand), in world space.</summary>
    public List<BlockRailWorld>? Rails(Entity rig) => _rails.TryGetValue(rig, out var l) && l.Count > 0 ? l : null;

    public override void Update(float deltaTime)
    {
        _entities.Clear();
        Core.World.Query(in _query, (Entity e) => _entities.Add(e));
        foreach (var e in _entities)
            if (SkeletonHierarchy.IsAlive(e)) Show(e);

        // Weapons lying on the floor are drawn where they lie (the item entity is the model's owner, slot 0).
        _floor.Clear();
        Core.World.Query(in _floorQuery, (Entity it) => _floor.Add(it));
        var floorSet = new HashSet<Entity>(_floor);
        foreach (var it in _floor)
        {
            if (!SkeletonHierarchy.IsAlive(it)) continue;
            var id = it.Get<WeaponItemComponent>().Weapon;
            var def = string.IsNullOrEmpty(id) ? null : Proto.TryIndex<WeaponDefinitionPrototype>(id);
            if (def == null) continue;
            var grip = def.FindSocket(WeaponSocketKind.Grip);
            Quaternion gripRot = grip?.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(grip!.Rotation) : Quaternion.Identity;
            // Flat on whatever it lies on.
            Vector3 up = it.Get<FloorItemComponent>().To.Up;
            Quaternion lies = up.LengthSquared() > 0.5f ? Upright.Tilt(up) : Quaternion.Identity;
            var at = it.Get<TransformComponent>().Position + Vector3.Transform(Vector3.UnitY * 0.03f + (grip?.Position ?? Vector3.Zero), lies).ToDouble();
            Place(it, 0, def, at, Quaternion.Normalize(Quaternion.Concatenate(gripRot, lies)), Where.Holstered, _floorPlaced);
        }
        // So are weapons on a belt that nobody wears.
        LooseContainerSystem.Collect(Core.World, _stored);
        foreach (var (container, slot, it) in _stored)
        {
            if (!it.Has<WeaponItemComponent>() || Proto.TryIndex<WeaponDefinitionPrototype>(it.Get<WeaponItemComponent>().Weapon) is not { } def ||
                !_inventory.TryContentWorld(container, slot, out var at, out var turn)) continue;
            floorSet.Add(it);
            Place(it, 0, def, at, HandSockets.Stowed(def, turn), Where.Holstered, _floorPlaced);
        }
        _floorPlaced.Clear();

        _stale.Clear();
        foreach (var key in _models.Keys)
        {
            if (!SkeletonHierarchy.IsAlive(key.Rig)) { _stale.Add(key); continue; }
            // A weapon that left the body (dropped, stolen) or a floor item that was picked up has no model any more.
            if (key.Rig.Has<NaturalWeaponsComponent>())
            {
                if (key.Slot != OffhandSlot && key.Slot >= new WeaponView(key.Rig).Count) _stale.Add(key);
            }
            else if (!floorSet.Contains(key.Rig)) _stale.Add(key);
        }
        foreach (var key in _stale)
        {
            foreach (var part in _models[key].Parts) if (SkeletonHierarchy.IsAlive(part)) DespawnEntity(part);
            _models.Remove(key);
            if (!SkeletonHierarchy.IsAlive(key.Item1)) { _rails.Remove(key.Item1); _placed.Remove(key.Item1); }
        }
    }

    private void Show(Entity e)
    {
        var weapons = new WeaponView(e);
        if (!_rails.TryGetValue(e, out var rails)) _rails[e] = rails = new List<BlockRailWorld>();
        if (!_placed.TryGetValue(e, out var placed)) _placed[e] = placed = new List<Placement>();
        rails.Clear();
        placed.Clear();

        var frame = PoseAuthoring.GetRigFrame(e);
        int held = _holsters.HeldSlot(e);
        var holster = e.Has<HolsterComponent>() ? e.Get<HolsterComponent>() : default;
        bool firearmDrawn = e.Has<FirearmComponent>() && e.Get<FirearmComponent>().Drawn;
        CombatWeaponPrototype? heldWeapon = null;

        for (int i = 0; i < weapons.Count; i++)
        {
            string? id = weapons.IdAt(i);
            var weapon = id != null ? Proto.TryIndex<CombatWeaponPrototype>(id) : null;
            var def = id != null ? Proto.TryIndex<WeaponDefinitionPrototype>(id) : null;
            if (i == held) heldWeapon = weapon;
            if (def == null || weapon == null) { Hide(e, i); continue; }

            bool thrown = weapons.ThrownAt(i);
            bool emptyStack = weapon.Count > 0 && weapons.ItemAt(i) != null && weapons.AmmoAt(i) <= 0;
            if (thrown || emptyStack) { Hide(e, i); continue; }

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
                if (weapon.Kind == WeaponKind.Firearm && firearmDrawn && !HasSkeleton(def)) { Hide(e, i); continue; } // FirearmViewSystem has it
                if (HandSockets.TryWorld(e, NaturalWeaponsComponent.HandBoneOf(e, def.HandBone), GripHand(def), out var hp, out var hr))
                {
                    bool lefty = NaturalWeaponsComponent.WieldsLeft(e);
                    // Up to the eyes it is exactly where they want it, however far the wrist can turn.
                    if (CloseLookWeapon.TryGrip(e, def, out var closeAt, out var closeTurn, out float close))
                    {
                        if (weapon.Kind == WeaponKind.Firearm && e.Has<FirearmViewComponent>() && e.Get<FirearmViewComponent>() is { Close: > 0f } view)
                            (closeAt, closeTurn) = (view.GripPosition, view.GripRotation);
                        hp += (closeAt - hp) * close;
                        hr = Quaternion.Normalize(Quaternion.Slerp(hr, CloseLookWeapon.HandTurn(e, def, closeTurn), close));
                    }
                    Place(e, i, def, hp, hr, Where.InHand, placed, lefty);
                    AddRails(def, hp, hr, rails, lefty);
                    continue;
                }
            }

            var stored = weapons.ItemAt(i);
            var socket = holster.Slots?.FirstOrDefault(s => s.Storage.Item == stored);
            if (socket == null && i == weapons.Current && holster.Slots != null)
                socket = WeaponGripSystem.Destination(holster.Slots, weapon, null);
            if (socket != null && HolsterSystem.TryHolsterWorld(e, frame, socket, out var sp, out var sr))
                Place(e, i, def, sp, HandSockets.Stowed(def, sr), Where.Holstered, placed);
            else
                Hide(e, i);
        }

        // Offhand (shield): on the off hand unless the weapon in hand needs both hands, or a drawn firearm has the off
        // hand on its support grip. Then it goes to its holster slot (the back, unless its definition names one).
        var offId = NaturalWeaponsComponent.OffhandOf(e);
        string? off = offId.IsValid ? offId.Id : null;
        var offDef = off != null ? Proto.TryIndex<WeaponDefinitionPrototype>(off) : null;
        bool offhandBusy = (heldWeapon?.TwoHanded ?? false) || (heldWeapon?.Kind == WeaponKind.Firearm && firearmDrawn);
        if (offDef == null) Hide(e, OffhandSlot);
        else if (!offhandBusy && HolsterSystem.TryHandSocket(e, offDef.SupportBone, out var op, out var or))
        {
            Place(e, OffhandSlot, offDef, op, or, Where.InOffhand, placed, NaturalWeaponsComponent.WieldsLeft(e));
            AddRails(offDef, op, or, rails, NaturalWeaponsComponent.WieldsLeft(e));
        }
        else if (StowSlot(holster, offDef) is { } stow && HolsterSystem.TryHolsterWorld(e, frame, stow, out var bp, out var br))
            Place(e, OffhandSlot, offDef, bp, br, Where.Holstered, placed);
        else Hide(e, OffhandSlot);
    }

    /// <summary>Where the off-hand item is carried when the off hand is busy: its definition's holster, else the back.</summary>
    private static HolsterSlot? StowSlot(in HolsterComponent holster, WeaponDefinitionPrototype def)
    {
        if (holster.Slots == null) return null;
        string name = string.IsNullOrWhiteSpace(def.Holster) ? "Back" : def.Holster;
        foreach (var slot in holster.Slots)
            if (string.Equals(slot.Name, name, StringComparison.OrdinalIgnoreCase)) return slot;
        return null;
    }

    /// <summary>Places the weapon so its Grip socket sits on <paramref name="gripPos"/> with the grip's frame at <paramref name="gripRot"/>.</summary>
    private void Place(Entity rig, int slot, WeaponDefinitionPrototype def, in Vector3D<double> gripPos, Quaternion gripRot, Where where, List<Placement> placed, bool mirror = false)
    {
        var grip = def.FindSocket(WeaponSocketKind.Grip);
        Quaternion gripLocalRot = grip?.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(grip!.Rotation) : Quaternion.Identity;
        if (mirror) gripLocalRot = FlipX(gripLocalRot);
        Vector3 gripLocalPos = mirror ? FlipX(grip?.Position ?? Vector3.Zero) : grip?.Position ?? Vector3.Zero;
        // gripWorld = gripLocal then weaponWorld  =>  weaponWorld = inverse(gripLocal) then gripWorld.
        Quaternion rot = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(gripLocalRot), gripRot));
        var origin = gripPos - Vector3.Transform(gripLocalPos, rot).ToDouble();

        var parts = EnsureModel(rig, slot, def);
        if (HasSkeleton(def) || HasModel(def))
        {
            if (parts.Count > 0 && SkeletonHierarchy.IsAlive(parts[0]))
            {
                Quaternion modelRot = def.ModelRotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(def.ModelRotation) : Quaternion.Identity;
                if (mirror) modelRot = FlipX(modelRot);
                ref var t = ref parts[0].Get<TransformComponent>();
                t.Position = origin + Vector3.Transform(mirror ? FlipX(def.ModelPosition) : def.ModelPosition, rot).ToDouble();
                t.Rotation = Quaternion.Normalize(Quaternion.Concatenate(modelRot, rot));
                t.Scale = def.ModelScale;
                t.WorldMatrix = t.LocalMatrix;
            }
            placed.Add(new Placement(slot, def.ID, where, origin, rot, mirror));
            return;
        }
        for (int i = 0; i < def.Parts.Count && i < parts.Count; i++)
        {
            var part = def.Parts[i];
            if (!SkeletonHierarchy.IsAlive(parts[i])) continue;
            ref var t = ref parts[i].Get<TransformComponent>();
            t.Position = origin + Vector3.Transform(mirror ? FlipX(part.Position) : part.Position, rot).ToDouble();
            t.Rotation = Quaternion.Normalize(Quaternion.Concatenate(mirror ? FlipX(part.Rotation) : part.Rotation, rot));
            t.Scale = part.Size;
            t.WorldMatrix = t.LocalMatrix;
        }
        placed.Add(new Placement(slot, def.ID, where, origin, rot, mirror));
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

    private static bool HasSkeleton(WeaponDefinitionPrototype def) => def.Skeleton.Length > 0;
    private static string GripHand(WeaponDefinitionPrototype def) => def.FindSocket(WeaponSocketKind.Grip)?.Hand ?? string.Empty;
    private static bool HasModel(WeaponDefinitionPrototype def) => !string.IsNullOrWhiteSpace(def.Model);

    private List<Entity> EnsureModel(Entity rig, int slot, WeaponDefinitionPrototype def)
    {
        var item = rig.Has<NaturalWeaponsComponent>() ? slot >= 0 ? new WeaponView(rig).ItemAt(slot) ?? Entity.Null : Entity.Null : rig;
        string key = HasSkeleton(def)
            ? def.ID + "@" + def.Skeleton + "#" + item.Id
            : HasModel(def)
            ? def.ID + "@" + def.Model
            : def.ID + "#" + def.Parts.Count + "#" + string.Join(",", def.Parts.Select(p => p.Color.GetHashCode()));
        if (_models.TryGetValue((rig, slot), out var model) && model.Def == key) return model.Parts;
        if (model.Parts != null)
            foreach (var p in model.Parts) if (SkeletonHierarchy.IsAlive(p)) DespawnEntity(p);
        if (HasSkeleton(def))
        {
            var ent = SpawnEntity();
            AddComponent(ent, new TransformComponent { Scale = Vector3.Zero });
            AddComponent(ent, new LoadMeshComponent { MeshPath = def.Skeleton });
            if (def.Materials.Count > 0) AddComponent(ent, new MaterialComponent { Slots = def.Materials.ToList() });
            AddComponent(ent, new WeaponModelComponent { Weapon = def.ID, Owner = rig, Item = item });
            var rigged = new List<Entity> { ent };
            _models[(rig, slot)] = (key, rigged);
            return rigged;
        }
        if (HasModel(def))
        {
            // The mesh file, loaded by MeshLoadSystem (shared with every other weapon drawing the same file).
            var ent = SpawnEntity();
            AddComponent(ent, new TransformComponent { Scale = Vector3.Zero });
            AddComponent(ent, new LoadMeshComponent { MeshPath = def.Model });
            var one = new List<Entity> { ent };
            _models[(rig, slot)] = (key, one);
            return one;
        }
        var parts = new List<Entity>(def.Parts.Count);
        foreach (var part in def.Parts)
        {
            var ent = SpawnEntity();
            AddComponent(ent, new TransformComponent { Scale = Vector3.Zero });
            uint mesh = _brushes.CubeMesh(part.Color);
            if (mesh != 0) AddComponent(ent, new RenderMeshComponent { MeshId = mesh });
            parts.Add(ent);
        }
        _models[(rig, slot)] = (key, parts);
        return parts;
    }

    private void Hide(Entity rig, int slot)
    {
        if (!_models.TryGetValue((rig, slot), out var model)) return;
        foreach (var p in model.Parts)
        {
            if (!SkeletonHierarchy.IsAlive(p)) continue;
            ref var t = ref p.Get<TransformComponent>();
            t.Scale = Vector3.Zero;
            t.WorldMatrix = t.LocalMatrix;
        }
    }
}
