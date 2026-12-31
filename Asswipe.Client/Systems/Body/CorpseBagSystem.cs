using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Converts dead ragdolls into lootable <c>CorpseBag</c> containers after an adaptive delay based on how many ragdolls
/// currently occupy the same local origin (<see cref="SpaceSystem.SlotOf"/>):
/// <list type="bullet">
/// <item>Few ragdolls in the origin (&lt;= <see cref="LowRagdollThreshold"/>): <see cref="MaxDelaySeconds"/> (5 minutes).</item>
/// <item>Heavy ragdoll load (&gt;= <see cref="HighRagdollThreshold"/>): <see cref="MinDelaySeconds"/> (30 seconds).</item>
/// </list>
/// Every item held, holstered, worn, or nested in worn containers — plus every non-gibbed/non-severed body part and
/// intact organ — is preserved inside the bag. The bag is tinted neutral gray or to the corpse's faction color.
/// </summary>
public sealed class CorpseBagSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private EntityHierarchySystem _hierarchy = default!;
    [Dependency] private LooseBodySystem _looseBodies = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private ArmorPieceSystem _armor = default!;
    [Dependency] private BagGridSystem _bags = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private DevConsoleSystem _console = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -50; // right after BodySystem (-54)

    /// <summary>Whether automatic dead-ragdoll-to-bag cleanup is active.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Minimum delay (seconds) under heavy ragdoll load in an origin (default 30 s).</summary>
    public float MinDelaySeconds { get; set; } = 30f;

    /// <summary>Maximum delay (seconds) when few ragdolls are in an origin (default 300 s / 5 minutes).</summary>
    public float MaxDelaySeconds { get; set; } = 300f;

    /// <summary>Ragdoll count in an origin at or below which <see cref="MaxDelaySeconds"/> applies.</summary>
    public int LowRagdollThreshold { get; set; } = 6;

    /// <summary>Ragdoll count in an origin at or above which <see cref="MinDelaySeconds"/> applies.</summary>
    public int HighRagdollThreshold { get; set; } = 30;

    /// <summary>Maximum corpses converted per scan tick to prevent frame hitches during mass casualties.</summary>
    public int MaxConversionsPerStep { get; set; } = 1;

    /// <summary>Total corpses condensed into bags since startup (diagnostics/tests).</summary>
    public int TotalBagsCreated { get; private set; }

    private const float ScanIntervalSeconds = 0.15f;

    private static readonly QueryDescription RagdollQuery = new QueryDescription().WithAll<RagdollComponent, TransformComponent>();
    private static readonly QueryDescription DeadQuery = new QueryDescription().WithAll<DeadComponent, RagdollComponent, TransformComponent>();
    private static readonly QueryDescription HoldQuery = new QueryDescription().WithAll<HandHoldComponent>();

    private readonly Dictionary<Entity, double> _deathStartedAt = new();
    private readonly Dictionary<int, int> _ragdollsPerOrigin = new();
    private readonly HashSet<Entity> _heldBodies = new();
    private readonly List<(Entity Corpse, int Origin, double Age)> _ready = new();
    private readonly List<Entity> _staleKeys = new();
    private float _scanTimer;

    public override void RegisterSystem()
    {
        _console.Commands.Register(
            "corpsebag",
            "corpsebag [status|now|on|off]",
            "Inspect per-origin ragdoll counts and adaptive corpse-bag delay (30s..300s), or bag all dead corpses now.",
            HandleConsole);
    }

    public override void Update(float deltaTime)
    {
        if (!Enabled) return;
        _scanTimer += deltaTime;
        if (_scanTimer < ScanIntervalSeconds) return;
        _scanTimer = 0f;

        double now = Timing.CurTime.TotalSeconds;

        // 1. Count active/limp/dead ragdolls per local origin (SpaceSystem slot).
        _ragdollsPerOrigin.Clear();
        Core.World.Query(in RagdollQuery, (Entity e, ref RagdollComponent ragdoll) =>
        {
            if (ragdoll.Mode == RagdollMode.Animated && !e.Has<DeadComponent>()) return;
            int slot = _spaces.SlotOf(e);
            _ragdollsPerOrigin[slot] = _ragdollsPerOrigin.TryGetValue(slot, out int c) ? c + 1 : 1;
        });

        // 2. Skip corpses currently being grappled/held by a living character.
        _heldBodies.Clear();
        Core.World.Query(in HoldQuery, (ref HandHoldComponent hold) =>
        {
            if (SkeletonHierarchy.IsAlive(hold.Body)) _heldBodies.Add(hold.Body);
        });

        // 3. Record death timestamps and collect corpses whose age meets their origin's adaptive threshold.
        _ready.Clear();
        Core.World.Query(in DeadQuery, (Entity corpse, ref DeadComponent dead) =>
        {
            if (!Eligible(corpse)) return;
            if (!_deathStartedAt.TryGetValue(corpse, out double diedAt))
            {
                _deathStartedAt[corpse] = now;
                return;
            }
            if (_heldBodies.Contains(corpse)) return;

            int origin = _spaces.SlotOf(corpse);
            int originRagdolls = _ragdollsPerOrigin.TryGetValue(origin, out int n) ? n : 1;
            float delay = CurrentDelayForCount(originRagdolls);
            double age = now - diedAt;
            if (age >= delay) _ready.Add((corpse, origin, age));
        });

        // 4. Convert oldest eligible corpses first, capped per scan tick to keep frame times flat.
        if (_ready.Count > 0)
        {
            if (_ready.Count > 1) _ready.Sort((a, b) => b.Age.CompareTo(a.Age));
            int limit = Math.Min(_ready.Count, Math.Max(1, MaxConversionsPerStep));
            for (int i = 0; i < limit; i++)
            {
                var (corpse, origin, _) = _ready[i];
                if (!SkeletonHierarchy.IsAlive(corpse) || !corpse.Has<DeadComponent>()) continue;
                ConvertCorpseToBag(corpse, origin);
            }
        }

        // 5. Prune revived or despawned entries from timestamp map.
        if (_deathStartedAt.Count > 0)
        {
            _staleKeys.Clear();
            foreach (var key in _deathStartedAt.Keys)
                if (!SkeletonHierarchy.IsAlive(key) || !key.Has<DeadComponent>()) _staleKeys.Add(key);
            for (int i = 0; i < _staleKeys.Count; i++) _deathStartedAt.Remove(_staleKeys[i]);
        }
    }

    /// <summary>Adaptive delay (s) for a given number of ragdolls in a local origin.</summary>
    public float CurrentDelayForCount(int ragdollsInOrigin) =>
        CorpseBagComponent.ComputeDelaySeconds(ragdollsInOrigin, MinDelaySeconds, MaxDelaySeconds, LowRagdollThreshold, HighRagdollThreshold);

    private bool Eligible(Entity corpse)
    {
        if (!SkeletonHierarchy.IsAlive(corpse) || !corpse.Has<DeadComponent>()) return false;
        if (corpse.Has<AdminGhostComponent>() || corpse.Has<GhostBodyComponent>()) return false;
        // Never vanish the local player's own body while they still control/view it.
        if (corpse.Has<CombatMovementComponent>() && corpse.Get<CombatMovementComponent>().PlayerControlled) return false;
        // On a connected multiplayer client, server-replicated bodies are owned by the server.
        if (_network.IsConnected && corpse.Has<NetworkIdComponent>()) return false;
        return true;
    }

    /// <summary>
    /// Immediately turns <paramref name="corpse"/> into a faction- or gray-colored <c>CorpseBag</c> containing all of its
    /// held/holstered/worn items and non-gibbed body parts, then despawns the corpse entity.
    /// </summary>
    public Entity ConvertCorpseToBag(Entity corpse, int? originSlotOverride = null)
    {
        if (!SkeletonHierarchy.IsAlive(corpse)) return Entity.Null;

        int originSlot = originSlotOverride ?? _spaces.SlotOf(corpse);
        Vector3D<double> dropOrigin = ResolveCorpsePosition(corpse);
        Landing landing = _gravity.Land(dropOrigin);
        FactionId faction = corpse.Has<FactionComponent>() ? corpse.Get<FactionComponent>().Faction : FactionId.Neutral;
        string cause = corpse.Has<DeadComponent>() ? corpse.Get<DeadComponent>().Cause : string.Empty;
        string sourceName = corpse.Has<SpawnedFromComponent>() ? corpse.Get<SpawnedFromComponent>().Prototype : $"#{corpse.Id}";

        // 1. Collect every existing entity held, holstered, worn, or nested in worn containers BEFORE despawning corpse.
        var contents = new List<Entity>();
        var seen = new HashSet<Entity>();
        CollectEquipmentAndItems(corpse, contents, seen);

        // 2. Materialize all intact (non-gibbed / non-severed / non-destroyed) body parts and organs.
        CollectIntactBodyParts(corpse, landing.Rest, contents, seen);

        // 3. Spawn and configure the CorpseBag at the landed ground position with gray or faction color.
        Entity bag = SpawnCorpseBag(landing, faction, sourceName, cause, originSlot, contents.Count);
        if (!SkeletonHierarchy.IsAlive(bag)) return Entity.Null;

        // 4. Insert every collected entity into the bag's grid (auto-expanding rows so nothing is ever lost).
        for (int i = 0; i < contents.Count; i++)
        {
            var item = contents[i];
            if (!SkeletonHierarchy.IsAlive(item) || item == bag) continue;
            PrepareItemForStorage(item, landing.Rest);
            InsertExpanding(bag, item);
            _bags.Hide(item);
        }

        // 5. Despawn the corpse (ParentCleanupSystem cascades bones/organs; RagdollSystem.PurgeDead releases physics bodies).
        _deathStartedAt.Remove(corpse);
        DespawnEntity(corpse);
        TotalBagsCreated++;
        return bag;
    }

    private static Vector3D<double> ResolveCorpsePosition(Entity corpse)
    {
        if (corpse.Has<RagdollComponent>())
        {
            var r = corpse.Get<RagdollComponent>();
            if (r.HasRootBody && double.IsFinite(r.RootBodyPosition.X) && double.IsFinite(r.RootBodyPosition.Y) && double.IsFinite(r.RootBodyPosition.Z))
                return r.RootBodyPosition;
        }
        if (HolsterSystem.TryBone(corpse, "hips", out var hips))
        {
            var wp = SkeletonHierarchy.ComputeWorldMatrix(hips).GetTranslation();
            if (double.IsFinite(wp.X) && double.IsFinite(wp.Y) && double.IsFinite(wp.Z)) return wp;
        }
        return corpse.Has<TransformComponent>() ? corpse.Get<TransformComponent>().Position : default;
    }

    private Entity SpawnCorpseBag(in Landing landing, FactionId faction, string sourceName, string cause, int originSlot, int expectedItems = 12)
    {
        Entity bag = Proto.HasEntityPrototype("CorpseBag")
            ? Proto.SpawnFromPrototype("CorpseBag")
            : SpawnEntity();
        if (!SkeletonHierarchy.IsAlive(bag)) return Entity.Null;

        Vector3 up = landing.Up.LengthSquared() > 0.5f ? Vector3.Normalize(landing.Up) : Vector3.UnitY;
        Quaternion tilt = Upright.Tilt(up);
        uint hash = (uint)(bag.Id * 2654435761u ^ Environment.TickCount);
        float yaw = ((hash & 0x3FF) / 1023f) * MathF.Tau;
        Quaternion rot = Quaternion.Normalize(Quaternion.Concatenate(tilt, Quaternion.CreateFromAxisAngle(up, yaw)));
        Vector3D<double> pos = landing.Rest + (up * 0.08f).ToDouble();

        var tx = bag.Has<TransformComponent>() ? bag.Get<TransformComponent>() : new TransformComponent { Scale = new Vector3(1.35f) };
        tx.Position = pos;
        tx.Rotation = rot;
        if (tx.Scale.LengthSquared() < 1e-4f) tx.Scale = new Vector3(1.35f);
        tx.WorldMatrix = tx.LocalMatrix;
        AddComponent(bag, tx);

        if (!bag.Has<ItemComponent>())
            AddComponent(bag, new ItemComponent { Size = ItemSize.Huge, CellsWide = 2, CellsHigh = 2 });
        int preHeight = Math.Max(6, (expectedItems + 5) / 6 + 4);
        if (!bag.Has<InventoryGridComponent>())
            AddComponent(bag, new InventoryGridComponent { Width = 6, Height = preHeight, OpenSeconds = 0.35f, PouchOffset = new Vector3(0f, 0.12f, 0f) });
        else
        {
            ref var existingGrid = ref bag.Get<InventoryGridComponent>();
            if (existingGrid.Height < preHeight)
            {
                existingGrid.Height = preHeight;
                existingGrid.Grid = null;
            }
        }

        // Fresh material slots copy so we never mutate shared prototype state: neutral gray or faction color.
        var mat = bag.Has<MaterialComponent>() ? bag.Get<MaterialComponent>() : new MaterialComponent();
        mat.Slots = CorpseBagComponent.BuildMaterialSlots(faction);
        AddComponent(bag, mat);

        AddComponent(bag, new CorpseBagComponent
        {
            Faction = faction,
            SourceName = sourceName,
            CauseOfDeath = cause,
            OriginSlot = originSlot,
        });

        AddComponent(bag, new FloorItemComponent
        {
            Falling = false,
            To = landing,
            RestRotation = rot,
            HasRestRotation = true,
        });

        if (originSlot != 0) AddComponent(bag, new InSpaceComponent { Slot = originSlot });
        return bag;
    }

    private void CollectEquipmentAndItems(Entity corpse, List<Entity> contents, HashSet<Entity> seen)
    {
        void AddUnique(Entity item)
        {
            if (!SkeletonHierarchy.IsAlive(item) || item == corpse) return;
            if (seen.Add(item)) contents.Add(item);
        }

        // 1. Items held in any hand (unparent BEFORE corpse despawn so ParentCleanupSystem doesn't cascade-delete them).
        foreach (var hand in HandsSystem.All(corpse))
        {
            var held = HandsSystem.Held(hand);
            if (held == Entity.Null) continue;
            _hands.Unparent(corpse, held);
            if (SkeletonHierarchy.TryGetParent(held, out var p)) _hierarchy.DetachChild(p, held);
            if (hand.Has<HandComponent>()) hand.Get<HandComponent>().Held = Entity.Null;
            AddUnique(held);
        }

        // 2. Holstered weapons (e.g. StartingWeapon / stowed firearms & blades).
        if (corpse.Has<HolsterComponent>() && corpse.Get<HolsterComponent>().Slots is { } holsters)
        {
            for (int i = 0; i < holsters.Count; i++)
            {
                var item = holsters[i].Storage.Item;
                if (!SkeletonHierarchy.IsAlive(item)) continue;
                holsters[i].Storage.Item = Entity.Null;
                AddUnique(item);
            }
        }

        // 3. Worn armor pieces, belts, bags, garments, and everything stored inside their slots/grids.
        var wornPieces = new List<Entity>();
        if (corpse.Has<WornArmorComponent>() && corpse.Get<WornArmorComponent>().Pieces is { } pieces)
            wornPieces.AddRange(pieces);
        if (_inventory.AppliedTo(corpse) is { } applied)
        {
            foreach (var p in applied.PiecesBySocket.Values)
                if (!wornPieces.Contains(p)) wornPieces.Add(p);
        }

        foreach (var piece in wornPieces)
        {
            if (!SkeletonHierarchy.IsAlive(piece)) continue;
            ExtractNestedItems(corpse, piece, AddUnique);
            _inventory.RemoveWear(corpse, piece);
            _armor.Unequip(piece);
            AddUnique(piece);
        }

        // 4. Any remaining tracked InventorySystem attachments (prevent InventorySystem.Forget from despawning them!).
        if (_inventory.AppliedTo(corpse) is { } remaining)
        {
            foreach (var (item, container, slotIdx) in remaining.Attached.ToArray())
            {
                if (SkeletonHierarchy.IsAlive(container) && container.Has<ContainerComponent>() &&
                    slotIdx >= 0 && slotIdx < container.Get<ContainerComponent>().Slots.Count &&
                    container.Get<ContainerComponent>().Slots[slotIdx].Item == item)
                {
                    container.Get<ContainerComponent>().Slots[slotIdx].Item = Entity.Null;
                }
                _inventory.ForgetAttachment(corpse, item);
                AddUnique(item);
            }
        }
    }

    private void ExtractNestedItems(Entity corpse, Entity container, Action<Entity> collect)
    {
        if (container.Has<ContainerComponent>() && container.Get<ContainerComponent>().Slots is { } slots)
        {
            for (int i = 0; i < slots.Count; i++)
            {
                var item = slots[i].Item;
                if (!SkeletonHierarchy.IsAlive(item)) continue;
                slots[i].Item = Entity.Null;
                _inventory.ForgetAttachment(corpse, item);
                collect(item);
            }
        }
        if (container.Has<InventoryGridComponent>())
        {
            ref var grid = ref container.Get<InventoryGridComponent>();
            grid.IsOpen = false;
            grid.OpenedBy = Entity.Null;
            if (grid.Entries is { Count: > 0 } entries)
            {
                var copy = entries.ToArray();
                for (int i = 0; i < copy.Length; i++)
                {
                    var item = copy[i].Item;
                    grid.Remove(item);
                    if (SkeletonHierarchy.IsAlive(item)) collect(item);
                }
            }
        }
    }

    private void CollectIntactBodyParts(Entity corpse, Vector3D<double> at, List<Entity> contents, HashSet<Entity> seen)
    {
        var wounds = WoundWork.Of(corpse);

        // 1. Limbs (arms and legs that were NOT severed / gibbed).
        if (corpse.Has<LimbConditionComponent>() || corpse.Has<LimbsComponent>())
        {
            foreach (var limb in Enum.GetValues<Limb>())
            {
                if (LimbSystem.StateOf(corpse, limb) == LimbState.Gone) continue;
                var socket = LimbSystem.Of(corpse, limb);
                PartSlot slot = LimbConditionComponent.SlotOf(limb);
                BodyPartComponent part = socket != null
                    ? socket.Part
                    : new BodyPartComponent { Slot = slot, Health = 60f, MaxHealth = 60f, Strength = 1f };

                if (!part.Machine && wounds != null)
                    part.Health = MathF.Max(0f, part.MaxHealth - wounds.Damage(limb));

                string protoId = !string.IsNullOrEmpty(part.Item)
                    ? part.Item
                    : slot == PartSlot.Arm ? "ArmPart" : "LegPart";
                var spawned = SpawnBodyPartItem(protoId, in part, at);
                if (SkeletonHierarchy.IsAlive(spawned) && seen.Add(spawned)) contents.Add(spawned);
            }
        }

        // 2. Head, Torso, and all intact (not removed and not destroyed/gibbed) internal organs.
        if (corpse.Has<BodyComponent>())
        {
            var bones = SkeletonHierarchy.BoneMap(corpse);
            if (bones.Count == 0 || bones.ContainsKey("head"))
            {
                var head = SpawnBodyPartItem("HeadPart", new BodyPartComponent { Slot = PartSlot.Head, Health = 60f, MaxHealth = 60f, Strength = 1f }, at);
                if (SkeletonHierarchy.IsAlive(head) && seen.Add(head)) contents.Add(head);
            }
            if (bones.Count == 0 || bones.ContainsKey("chest") || bones.ContainsKey("hips"))
            {
                var torso = SpawnBodyPartItem("TorsoPart", new BodyPartComponent { Slot = PartSlot.Torso, Health = 100f, MaxHealth = 100f, Strength = 1f }, at);
                if (SkeletonHierarchy.IsAlive(torso) && seen.Add(torso)) contents.Add(torso);
            }

            var organs = corpse.Get<BodyComponent>().OrganEntities;
            if (organs != null)
            {
                for (int i = 0; i < organs.Count; i++)
                {
                    var organ = organs[i];
                    if (!SkeletonHierarchy.IsAlive(organ) || !organ.Has<OrganComponent>()) continue;
                    var o = organ.Get<OrganComponent>();
                    if (o.Out || o.Destroyed || o.Health <= 0f) continue;

                    string? protoId = !string.IsNullOrEmpty(o.Item) ? o.Item : OrganProtoId(o.Kind);
                    if (string.IsNullOrEmpty(protoId)) continue;

                    var part = OrganSwap.TakeOut(organ);
                    if (o.Kind == OrganKind.Brain) part.Slot = PartSlot.Brain;
                    var spawned = SpawnBodyPartItem(protoId, in part, at);
                    if (SkeletonHierarchy.IsAlive(spawned) && seen.Add(spawned)) contents.Add(spawned);
                }
            }
        }
    }

    private Entity SpawnBodyPartItem(string protoId, in BodyPartComponent part, Vector3D<double> at)
    {
        if (!Proto.HasEntityPrototype(protoId)) return Entity.Null;
        var item = Proto.SpawnFromPrototype(protoId);
        if (!SkeletonHierarchy.IsAlive(item)) return Entity.Null;
        AddComponent(item, part);
        if (!item.Has<TransformComponent>()) AddComponent(item, new TransformComponent { Position = at, Scale = Vector3.One });
        else item.Get<TransformComponent>().Position = at;
        return item;
    }

    private static string? OrganProtoId(OrganKind kind) => kind switch
    {
        OrganKind.Brain => "BrainPart",
        OrganKind.Heart => "HeartPart",
        OrganKind.Lung => "LungPart",
        OrganKind.Liver => "LiverPart",
        OrganKind.Stomach => "StomachPart",
        OrganKind.Eye => "EyePart",
        OrganKind.Ear => "EarPart",
        _ => null,
    };

    private void PrepareItemForStorage(Entity item, Vector3D<double> at)
    {
        if (SkeletonHierarchy.TryGetParent(item, out var parent)) _hierarchy.DetachChild(parent, item);
        if (item.Has<FloorItemComponent>()) RemoveComponent<FloorItemComponent>(item);
        _looseBodies.Still(item);
        if (!item.Has<TransformComponent>()) AddComponent(item, new TransformComponent { Position = at, Scale = Vector3.One });
        else item.Get<TransformComponent>().Position = at;
        if (!item.Has<ItemComponent>()) AddComponent(item, new ItemComponent());
    }

    private static bool InsertExpanding(Entity bag, Entity item)
    {
        ref var grid = ref bag.Get<InventoryGridComponent>();
        var size = item.Has<ItemComponent>() ? item.Get<ItemComponent>() : new ItemComponent();
        int w = Math.Max(1, size.CellsWide);
        int h = Math.Max(1, size.CellsHigh);
        if (w > grid.Width)
        {
            grid.Width = w;
            RebuildGridOccupancy(ref grid);
        }

        for (int attempt = 0; attempt < 16; attempt++)
        {
            var g = grid.GridOf();
            for (int row = 0; row <= grid.Height - h; row++)
            {
                for (int col = 0; col <= grid.Width - w; col++)
                {
                    if (g.Fits(col, row, w, h) && grid.Insert(item, col, row, w, h))
                        return true;
                }
            }
            // Grow rows so every entity from the corpse fits cleanly inside the bag.
            grid.Height += Math.Max(2, h);
            RebuildGridOccupancy(ref grid);
        }
        return false;
    }

    private static void RebuildGridOccupancy(ref InventoryGridComponent grid)
    {
        var fresh = new Asswipe.Shared.Items.ItemGrid(grid.Width, grid.Height);
        if (grid.Entries != null)
        {
            foreach (var e in grid.Entries)
                if (fresh.Fits(e.X, e.Y, e.W, e.H)) fresh.Fill(e.X, e.Y, e.W, e.H, true);
        }
        grid.Grid = fresh;
    }

    private void HandleConsole(ConsoleContext ctx)
    {
        string verb = ctx.Args.Length > 0 ? ctx.Args[0].ToLowerInvariant() : "status";
        switch (verb)
        {
            case "on":
                Enabled = true;
                ctx.Success("CorpseBagSystem enabled.");
                return;
            case "off":
                Enabled = false;
                ctx.Success("CorpseBagSystem disabled.");
                return;
            case "now":
            {
                var corpses = new List<Entity>();
                Core.World.Query(in DeadQuery, (Entity e) => { if (Eligible(e)) corpses.Add(e); });
                int bagged = 0;
                foreach (var c in corpses)
                    if (ConvertCorpseToBag(c) != Entity.Null) bagged++;
                ctx.Success($"Condensed {bagged} dead corpse(s) into loot bags.");
                return;
            }
            default:
            {
                _ragdollsPerOrigin.Clear();
                Core.World.Query(in RagdollQuery, (Entity e, ref RagdollComponent r) =>
                {
                    if (r.Mode == RagdollMode.Animated && !e.Has<DeadComponent>()) return;
                    int slot = _spaces.SlotOf(e);
                    _ragdollsPerOrigin[slot] = _ragdollsPerOrigin.TryGetValue(slot, out int c) ? c + 1 : 1;
                });
                int deadCount = 0;
                Core.World.Query(in DeadQuery, (Entity e) => { if (Eligible(e)) deadCount++; });
                if (_ragdollsPerOrigin.Count == 0)
                {
                    ctx.Success($"CorpseBagSystem ({(Enabled ? "ON" : "OFF")}): 0 active/dead ragdolls, {TotalBagsCreated} bags created. Range: {MinDelaySeconds:0}s..{MaxDelaySeconds:0}s.");
                    return;
                }
                var parts = _ragdollsPerOrigin.OrderBy(kv => kv.Key)
                    .Select(kv => $"origin {kv.Key}: {kv.Value} ragdolls -> {CurrentDelayForCount(kv.Value):0.#}s");
                ctx.Success($"CorpseBagSystem ({(Enabled ? "ON" : "OFF")}): {deadCount} eligible corpses, {TotalBagsCreated} bags created | {string.Join("; ", parts)}");
                return;
            }
        }
    }
}
