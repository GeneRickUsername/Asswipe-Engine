using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Maps;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Inventory;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Inventory;

/// <summary>
/// Applies <see cref="InventoryPrototype"/>s (kits): to every character spawned with a <see cref="LoadKitComponent"/>, and
/// on demand (<see cref="Apply"/>, the Inventory Editor's preview).
///
/// <para>Spawn flow: <c>MapSystem.SpawnCharacter</c> (the single-player player, map enemy spawns, server players) raises
/// <see cref="CharacterSpawnedEvent"/>; a character with LoadKit is queued and dressed as soon as its skeleton is up
/// (the mesh loads asynchronously, so usually a frame or two later; armor needs the bones to sit on). Entities that get
/// LoadKit any other way (spawned from a prototype by a script, the component added at runtime) are picked up by the
/// same per-frame check. Each entity is dressed once per kit id.</para>
///
/// <list type="bullet">
/// <item>Armor: each entry's piece is spawned and worn at its socket's bone and fit (<see cref="ArmorPieceSystem.Equip"/>).</item>
/// <item>Weapons stay in container slots. A holster socket is added for
/// them and moved onto the container slot every frame, so the stowed weapon follows the belt or bandolier exactly, and
/// swaps draw from it.</item>
/// <item>Other items are spawned and kept at their slot.</item>
/// </list>
/// What was spawned is remembered here (the component itself only names the inventory), so <see cref="Clear"/> takes it
/// all off again.
/// </summary>
public sealed class InventorySystem : EntitySystem
{
    [Dependency] private ArmorPieceSystem _pieces = default!;
    [Dependency] private ScabbardPhysicsSystem _scabbards = default!;
    [Dependency] private MapBrushSystem _brushes = default!;
    [Dependency] private Asswipe.Systems.Physics.RagdollSystem _ragdolls = default!;

    private static readonly Vector4 PlaceholderColor = new(0.42f, 0.45f, 0.38f, 1f);

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 38;

    /// <summary>What an applied inventory put on one entity.</summary>
    public sealed class Applied
    {
        public string Inventory = string.Empty;
        public readonly Dictionary<string, Entity> PiecesBySocket = new(StringComparer.Ordinal);
        public readonly List<(Entity Item, Entity Container, int Slot)> Attached = new();
        public readonly List<(HolsterSlot Holster, Entity Container, int Slot)> Holsters = new();
        public readonly List<string> Problems = new();
    }

    private readonly QueryDescription _loaders = new QueryDescription().WithAll<LoadKitComponent>();
    private readonly Dictionary<Entity, Applied> _applied = new();
    /// <summary>Kit each LoadKit entity was last dressed from by its component (editor applies don't count).</summary>
    private readonly Dictionary<Entity, string> _loaded = new();
    /// <summary>Characters spawned with LoadKit, waiting for their skeleton (in spawn order).</summary>
    private readonly List<Entity> _spawned = new();
    private readonly List<Entity> _list = new();
    private readonly List<Entity> _stale = new();

    public IReadOnlyDictionary<Entity, Applied> AppliedInventories => _applied;
    public Applied? AppliedTo(Entity e) => _applied.TryGetValue(e, out var a) ? a : null;

    /// <summary>A character came out of the spawn flow: dress it from its LoadKit as soon as it can wear armor.</summary>
    [Event]
    public void OnCharacterSpawned(ref CharacterSpawnedEvent ev)
    {
        var e = ev.Entity;
        if (!SkeletonHierarchy.IsAlive(e) || !e.Has<LoadKitComponent>()) return;
        _loaded.Remove(e); // a fresh spawn always gets its kit, even if an entity id is reused
        if (!_spawned.Contains(e)) _spawned.Add(e);
        TryLoadKit(e); // the skeleton is usually not up yet; Update retries
    }

    /// <summary>True while <paramref name="e"/> has a LoadKit it has not been dressed from yet (spawned, rig loading). A server dresses its own bodies.</summary>
    public bool KitPending(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<LoadKitComponent>() && !e.Has<NetworkIdComponent>() && e.Get<LoadKitComponent>().Inventory is { IsValid: true } id
        && (!_loaded.TryGetValue(e, out var done) || done != id.Id);

    /// <summary>Dresses <paramref name="e"/> from its LoadKit if it has not been yet and its rig is ready.</summary>
    private bool TryLoadKit(Entity e)
    {
        if (!KitPending(e) || !SkeletonReady(e)) return false;
        string id = e.Get<LoadKitComponent>().Inventory.Id!;
        _loaded[e] = id;
        var a = Apply(e, id);
        if (a != null) LogInfo($"#{e.Id} spawned with kit '{id}': {a.PiecesBySocket.Count} armor pieces, {a.Attached.Count + a.Holsters.Count} items.");
        return true;
    }

    public override void Update(float deltaTime)
    {
        // Spawned characters first (in spawn order), then anything else that carries a LoadKit.
        for (int i = _spawned.Count - 1; i >= 0; i--)
        {
            var e = _spawned[i];
            if (!KitPending(e)) { _spawned.RemoveAt(i); continue; }
            if (TryLoadKit(e)) _spawned.RemoveAt(i);
        }
        _list.Clear();
        Core.World.Query(in _loaders, (Entity e) => _list.Add(e));
        foreach (var e in _list) TryLoadKit(e);

        _stale.Clear();
        var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
        bool crowd = _applied.Count > 24 && eye != default;
        uint frame = Timing.CurFrame;
        foreach (var (e, a) in _applied)
        {
            if (!SkeletonHierarchy.IsAlive(e)) { _stale.Add(e); continue; }
            if (_ragdolls.IsWritebackSkipped(e)) continue;
            if (crowd && e.Has<TransformComponent>())
            {
                double d2 = (e.Get<TransformComponent>().Position - eye).LengthSquared;
                if (d2 > 22.0 * 22.0 && (((uint)e.Id + frame) & 3u) != 0u) continue;
            }
            Follow(e, a);
        }
        foreach (var e in _stale) Forget(e);
        // Forget entities that died or lost their LoadKit periodically (zero per-frame LINQ churn).
        if (_loaded.Count > 0 && (frame & 63u) == 0u)
        {
            _stale.Clear();
            foreach (var k in _loaded.Keys)
                if (!SkeletonHierarchy.IsAlive(k) || !k.Has<LoadKitComponent>()) _stale.Add(k);
            for (int i = 0; i < _stale.Count; i++) _loaded.Remove(_stale[i]);
        }
    }

    /// <summary>True once the rig's bones exist (the mesh has loaded).</summary>
    private static bool SkeletonReady(Entity e) => HolsterSystem.TryBone(e, "hips", out _) || HolsterSystem.TryBone(e, "chest", out _);

    // =========================================================================================================
    // Apply / clear
    // =========================================================================================================

    /// <summary>Takes off what an earlier inventory put on <paramref name="e"/>, then dresses it from <paramref name="inventoryId"/>.</summary>
    public Applied? Apply(Entity e, string inventoryId)
    {
        var inv = Proto.TryIndex<InventoryPrototype>(inventoryId);
        if (inv == null)
        {
            LogError($"Inventory '{inventoryId}' does not exist.");
            _applied[e] = new Applied { Inventory = inventoryId, Problems = { $"inventory '{inventoryId}' not found" } };
            return null;
        }
        return Apply(e, inv);
    }

    /// <summary>
    /// Dresses <paramref name="e"/> from <paramref name="inv"/>: each armor entry's piece is worn at the body's armor socket
    /// of that name (its <see cref="ArmorSocketsComponent"/>: bone, fit and scale). The editor passes its unsaved working
    /// copy, its unsaved <paramref name="sockets"/>, and <paramref name="containers"/> to replace a piece's Container slots
    /// (by piece id) with its unsaved ones.
    /// </summary>
    public Applied Apply(Entity e, InventoryPrototype inv, Func<string, ContainerComponent?>? containers = null, IReadOnlyList<ArmorSocket>? sockets = null)
    {
        sockets ??= e.Has<ArmorSocketsComponent>() ? e.Get<ArmorSocketsComponent>().Sockets : null;
        Clear(e);
        var a = new Applied { Inventory = inv.ID };
        _applied[e] = a;

        foreach (var entry in inv.Armor)
        {
            if (string.IsNullOrEmpty(entry.Item)) continue;
            var socket = sockets?.FirstOrDefault(s => string.Equals(s.Name, entry.Socket, StringComparison.Ordinal));
            if (socket == null) a.Problems.Add($"armor '{entry.Item}': the body has no armor socket '{entry.Socket}' (worn at the piece's own fit)");
            var piece = socket != null
                ? _pieces.Equip(e, entry.Item, socket.Bone, socket.Offset, socket.SafeRotation, socket.SafeScale)
                : _pieces.Equip(e, entry.Item);
            if (piece == Entity.Null) { a.Problems.Add($"'{entry.Item}' is not an armor piece"); continue; }
            if (containers?.Invoke(entry.Item) is { } working)
            {
                if (piece.Has<ContainerComponent>()) piece.Get<ContainerComponent>() = working;
                else AddComponent(piece, working);
            }
            a.PiecesBySocket[entry.Socket] = piece;
        }

        foreach (var item in inv.Items)
        {
            if (string.IsNullOrEmpty(item.Item)) continue;
            if (!a.PiecesBySocket.TryGetValue(item.Container, out var container) || !container.Has<ContainerComponent>())
            {
                a.Problems.Add($"'{item.Item}': no container worn at '{item.Container}'");
                continue;
            }
            var slots = container.Get<ContainerComponent>().Slots;
            int slot = slots.FindIndex(s => s.Name == item.Slot);
            if (slot < 0) { a.Problems.Add($"'{item.Item}': container at '{item.Container}' has no slot '{item.Slot}'"); continue; }
            var weapon = ItemFactory.WeaponOf(Proto, item.Item);
            if (weapon == null && Proto.TryGetEntityPrototype(item.Item) == null) { a.Problems.Add($"'{item.Item}' is neither a weapon nor an entity"); continue; }
            var stored = weapon != null ? ItemFactory.SpawnWeapon(Proto, Core.World, weapon, item.Count) : Proto.SpawnFromPrototype(item.Item);
            if (!SkeletonHierarchy.IsAlive(stored)) { a.Problems.Add($"'{item.Item}' did not spawn"); continue; }
            if (!slots[slot].Takes(stored, weapon) && !slots[slot].Takes(item.Item, weapon)) a.Problems.Add($"slot '{item.Slot}' does not take '{item.Item}' (stored anyway)");
            if (weapon != null) AttachWeapon(e, a, stored, weapon, container, slot);
            else AttachItem(a, stored, container, slot);
        }

        Follow(e, a);
        foreach (var p in a.Problems) LogWarning($"Inventory '{inv.ID}' on #{e.Id}: {p}");
        return a;
    }

    /// <summary>Puts an existing piece on the body at its armor socket of that name. False while the rig is loading.</summary>
    public bool WearPiece(Entity body, Entity piece, string socketName)
    {
        if (!SkeletonReady(body)) return false;
        if (!_applied.TryGetValue(body, out var a)) _applied[body] = a = new Applied();
        var socket = body.Has<ArmorSocketsComponent>() ? body.Get<ArmorSocketsComponent>().Find(socketName) : null;
        if (socket != null) _pieces.Wear(body, piece, socket.Bone, socket.Offset, socket.SafeRotation, socket.SafeScale);
        else _pieces.Wear(body, piece);
        a.PiecesBySocket[socketName] = piece;
        TrackContents(body, piece);
        return true;
    }

    /// <summary>What a container already holds when it is put on goes along with its wearer from now on.</summary>
    internal void TrackContents(Entity owner, Entity container)
    {
        if (!container.Has<ContainerComponent>()) return;
        var slots = container.Get<ContainerComponent>().Slots;
        for (int i = 0; i < slots.Count; i++)
            if (SkeletonHierarchy.IsAlive(slots[i].Item)) TrackSlot(owner, container, i, slots[i].Item, WeaponOf(slots[i].Item));
    }

    /// <summary>The weapon an item is, or null.</summary>
    public CombatWeaponPrototype? WeaponOf(Entity item) =>
        item.Has<WeaponItemComponent>() ? Proto.TryIndex<CombatWeaponPrototype>(item.Get<WeaponItemComponent>().Weapon) : null;

    /// <summary>Puts an existing item in a slot of a piece the body wears. False when it can't go there (yet).</summary>
    public bool StoreInSlot(Entity body, Entity container, string slotName, Entity item)
    {
        if (AppliedTo(body) is not { } a || !a.PiecesBySocket.ContainsValue(container)) return false;
        var slots = container.Get<ContainerComponent>().Slots;
        int slot = slots.FindIndex(s => s.Name == slotName);
        if (slot < 0 || SkeletonHierarchy.IsAlive(slots[slot].Item)) return false;
        if (item.Has<WeaponItemComponent>() && Proto.TryIndex<CombatWeaponPrototype>(item.Get<WeaponItemComponent>().Weapon) is { } weapon)
            AttachWeapon(body, a, item, weapon, container, slot);
        else AttachItem(a, item, container, slot);
        Follow(body, a);
        return true;
    }

    private void AttachWeapon(Entity e, Applied a, Entity item, CombatWeaponPrototype weapon, Entity container, int slot)
    {
        var def = container.Get<ContainerComponent>().Slots[slot];
        def.Item = item;
        if (!e.Has<HolsterComponent>()) AddComponent(e, new HolsterComponent());
        ref var h = ref e.Get<HolsterComponent>();
        // The slot may have its holster from a weapon it held before.
        int before = a.Holsters.FindIndex(entry => entry.Container == container && entry.Slot == slot);
        if (before >= 0)
        {
            var old = a.Holsters[before].Holster;
            if (old.Storage == def && old.Takes(weapon) && h.Slots.Contains(old)) return;
            h.Slots.Remove(old);
            a.Holsters.RemoveAt(before);
        }
        var holster = new HolsterSlot
        {
            Name = $"{container.Get<ArmorPieceComponent>().Name}/{def.Name}",
            Bone = container.Get<ArmorPieceComponent>().WornBone,
            Accepts = new List<WeaponKind> { weapon.Kind },
            OneHandedOnly = def.OneHandedOnly,
            Hand = def.Hand,
            Storage = def,
            ReservedFor = weapon.ID
        };
        h.Slots.Insert(0, holster); // ahead of the body's own slots, so the weapon is assigned here
        a.Holsters.Add((holster, container, slot));
    }

    internal Applied Track(Entity owner)
    {
        if (!_applied.TryGetValue(owner, out var applied)) _applied[owner] = applied = new Applied();
        return applied;
    }

    internal void TrackSlot(Entity owner, Entity container, int index, Entity item, CombatWeaponPrototype? weapon)
    {
        var applied = Track(owner);
        if (weapon != null)
            AttachWeapon(owner, applied, item, weapon, container, index);
        else applied.Attached.Add((item, container, index));
    }

    // Remove references owned by the kit without destroying the piece or its contents.
    internal void RemoveWear(Entity owner, Entity piece)
    {
        _pieces.Unequip(piece);
        if (AppliedTo(owner) is not { } applied) return;
        foreach (var socket in applied.PiecesBySocket.Where(kv => kv.Value == piece).Select(kv => kv.Key).ToArray())
            applied.PiecesBySocket.Remove(socket);
        foreach (var entry in applied.Holsters)
            if (entry.Container == piece && owner.Has<HolsterComponent>())
                owner.Get<HolsterComponent>().Slots.Remove(entry.Holster);
        applied.Holsters.RemoveAll(entry => entry.Container == piece);
        applied.Attached.RemoveAll(entry => entry.Container == piece);
    }

    public void ForgetAttachment(Entity owner, Entity item)
    {
        AppliedTo(owner)?.Attached.RemoveAll(entry => entry.Item == item);
    }

    private void AttachItem(Applied a, Entity item, Entity container, int slot)
    {
        if (!item.Has<TransformComponent>()) AddComponent(item, new TransformComponent { Scale = Vector3.One });
        // An item without a model is shown as a box of its Transform scale.
        if (!item.Has<RenderMeshComponent>() && !item.Has<LoadMeshComponent>() && _brushes.CubeMesh(PlaceholderColor) is var mesh && mesh != 0)
            AddComponent(item, new RenderMeshComponent { MeshId = mesh });
        container.Get<ContainerComponent>().Slots[slot].Item = item;
        a.Attached.Add((item, container, slot));
    }

    /// <summary>Takes off everything an inventory put on <paramref name="e"/>.</summary>
    public void Clear(Entity e)
    {
        if (!_applied.TryGetValue(e, out var a)) return;
        foreach (var piece in a.PiecesBySocket.Values)
        {
            _pieces.Unequip(piece);
            if (SkeletonHierarchy.IsAlive(piece)) DespawnEntity(piece);
        }
        foreach (var (item, _, _) in a.Attached) if (SkeletonHierarchy.IsAlive(item)) DespawnEntity(item);
        if (SkeletonHierarchy.IsAlive(e))
        {
            if (e.Has<HolsterComponent>() && a.Holsters.Count > 0)
            {
                ref var h = ref e.Get<HolsterComponent>();
                foreach (var (holster, cont, slotIndex) in a.Holsters)
                {
                    if (SkeletonHierarchy.IsAlive(holster.Storage.Item)) DespawnEntity(holster.Storage.Item);
                    h.Slots.Remove(holster);
                    if (SkeletonHierarchy.IsAlive(cont) && cont.Has<ContainerComponent>() && slotIndex < cont.Get<ContainerComponent>().Slots.Count)
                        cont.Get<ContainerComponent>().Slots[slotIndex].Item = Entity.Null;
                }
            }
        }
        _applied.Remove(e);
    }

    private void Forget(Entity e)
    {
        if (!_applied.TryGetValue(e, out var a)) return;
        // A server's items come and go when it says so.
        foreach (var gone in a.PiecesBySocket.Values.Concat(a.Attached.Select(entry => entry.Item)))
            if (SkeletonHierarchy.IsAlive(gone) && !gone.Has<NetworkIdComponent>()) DespawnEntity(gone);
        _applied.Remove(e);
    }

    // =========================================================================================================
    // Slots
    // =========================================================================================================

    /// <summary>World pose of slot <paramref name="slot"/> of a worn (or placed) container piece.</summary>
    public bool TrySlotWorld(Entity container, int slot, out Vector3D<double> position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        if (!SkeletonHierarchy.IsAlive(container) || !container.Has<ContainerComponent>()) return false;
        var slots = container.Get<ContainerComponent>().Slots;
        if (slot < 0 || slot >= slots.Count) return false;
        Vector3D<double> piecePos;
        Quaternion pieceRot;
        Vector3 pieceScale = Vector3.One;
        if (container.Has<ArmorPieceComponent>() && _pieces.TryWornPose(in container.Get<ArmorPieceComponent>(), out var wp, out var wr))
        {
            piecePos = wp;
            pieceRot = wr;
            pieceScale = ArmorSocket.SafeScaleOf(container.Get<ArmorPieceComponent>().WornScale);
        }
        else if (container.Has<TransformComponent>())
        {
            ref var t = ref container.Get<TransformComponent>();
            piecePos = t.Position;
            pieceRot = t.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(t.Rotation) : Quaternion.Identity;
            pieceScale = ArmorSocket.SafeScaleOf(t.Scale);
            if (container.Has<ParentComponent>())
            {
                // In a hand its transform is relative to the hand.
                var world = SkeletonHierarchy.ComputeWorldMatrix(container);
                piecePos = world.GetTranslation();
                pieceRot = BoneColliderMath.ExtractRotation(world);
            }
        }
        else return false;
        var s = slots[slot];
        // Slots scale with the piece (a belt on a bigger body puts its pouches further out); their rotation does not.
        Vector3 localPos = s.Position * pieceScale;
        Quaternion localRot = s.SafeRotation;
        // Keep scabbard-stowed weapons & holster bores locked to the dynamic pendulum/collision-avoided scabbard!
        if (s.Name.Contains("Scabbard", StringComparison.OrdinalIgnoreCase)
            && _scabbards.TryGetDynamicOffset(container, out var hingeLocal, out var deltaRot))
        {
            // Place stowed sword EXACTLY collinear with sword_scabbard.glb's mouth collar & tube centerline (0 mm offset)!
            Vector3 scaledHinge = hingeLocal * pieceScale;
            Vector3 tubeDir = Vector3.Normalize(Vector3.Transform(ScabbardPhysicsModel.RestTubeDirLocal, deltaRot));
            Vector3 mouthLocal = scaledHinge + Vector3.Transform(ScabbardPhysicsModel.MouthOffsetLocal, deltaRot);
            // Crossguard sits at weapon +Z = 0.090 m; WeaponPlacementSystem.Place subtracts Sword.yml Grip offset
            // (-0.02468, -0.03082, -0.00226) from slot world pos, so compensate here to seat blade dead-center in bore!
            localRot = Asswipe.Client.Systems.Combat.HolsterSystem.LookRotation(tubeDir, Vector3.UnitY);
            localPos = mouthLocal - tubeDir * 0.090f + Vector3.Transform(new Vector3(-0.02468f, -0.03082f, -0.00226f), localRot);
        }
        position = piecePos + Vector3.Transform(localPos, pieceRot).ToDouble();
        rotation = Quaternion.Normalize(Quaternion.Concatenate(localRot, pieceRot));
        return true;
    }

    /// <summary>Height (m) items lie at beside a container on the ground.</summary>
    private const float LyingHeight = 0.03f;

    /// <summary>
    /// Where the item in a slot is shown. As <see cref="TrySlotWorld"/>, except that what hangs down from a container lying
    /// on the ground lies flat instead, pointing away from it: hanging, it would be under the floor.
    /// </summary>
    public bool TryContentWorld(Entity container, int slot, out Vector3D<double> position, out Quaternion rotation)
    {
        if (!TrySlotWorld(container, slot, out position, out rotation)) return false;
        if (container.Has<ParentComponent>() || !container.Has<TransformComponent>() ||
            container.Has<ArmorPieceComponent>() && SkeletonHierarchy.IsAlive(container.Get<ArmorPieceComponent>().Wearer)) return true;
        var lying = container.Get<TransformComponent>();
        var turn = lying.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(lying.Rotation) : Quaternion.Identity;
        var at = container.Get<ContainerComponent>().Slots[slot];
        var place = at.Position * ArmorSocket.SafeScaleOf(lying.Scale);
        var points = Vector3.Transform(Vector3.UnitZ, at.SafeRotation);
        if (points.Y >= -0.1f) return true;
        // The way it leans already, or else straight out.
        var flat = points with { Y = 0f };
        if (flat.LengthSquared() < 0.01f) flat = place with { Y = 0f };
        flat = flat.LengthSquared() > 1e-6f ? Vector3.Normalize(flat) : Vector3.UnitZ;
        var tilt = Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(points, flat)), MathF.Acos(Math.Clamp(Vector3.Dot(points, flat), -1f, 1f)));
        position = lying.Position + Vector3.Transform(place with { Y = LyingHeight }, turn).ToDouble();
        rotation = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Concatenate(at.SafeRotation, tilt), turn));
        return true;
    }

    /// <summary>Moves attached items onto their slots and the added holster slots onto their container slots.</summary>
    private void Follow(Entity e, Applied a)
    {
        foreach (var (item, container, slot) in a.Attached)
        {
            if (!SkeletonHierarchy.IsAlive(item) || !TrySlotWorld(container, slot, out var pos, out var rot)) continue;
            ref var t = ref item.Get<TransformComponent>();
            t.Position = pos;
            t.Rotation = rot;
            t.WorldMatrix = t.LocalMatrix;
        }
        if (a.Holsters.Count == 0) return;
        var frame = PoseAuthoring.GetRigFrame(e);
        var inv = Quaternion.Inverse(frame.Rotation);
        foreach (var (holster, container, slot) in a.Holsters)
        {
            if (!TrySlotWorld(container, slot, out var pos, out var rot)) continue;
            // HolsterSlot: bone position + offset in the rig's orientation; rotation relative to the rig.
            Vector3D<double> basePoint = frame.Origin;
            if (!string.IsNullOrEmpty(holster.Bone) && HolsterSystem.TryBone(e, holster.Bone, out var bone))
            {
                var wm = bone.Get<TransformComponent>().WorldMatrix;
                basePoint = (wm.M44 != 0.0 ? wm : SkeletonHierarchy.ComputeWorldMatrix(bone)).GetTranslation();
            }
            holster.Position = Vector3.Transform((pos - basePoint).ToFloat(), inv);
            holster.Rotation = Quaternion.Normalize(Quaternion.Concatenate(rot, inv));
        }
    }
}
