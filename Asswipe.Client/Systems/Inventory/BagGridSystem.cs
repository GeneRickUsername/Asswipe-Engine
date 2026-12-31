using Asswipe.Client.Systems.Admin;
using Asswipe.Shared.Components;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Machines;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Economy;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Systems.Economy;

namespace Asswipe.Client.Systems.Inventory;

/// <summary>The open bag's cells. An item occupying multiple cells can be taken from any of them.</summary>
public sealed class BagGridSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private HandReachSystem _reach = default!;
    [Dependency] private WorthSystem _worth = default!;
    private readonly QueryDescription _players = new QueryDescription().WithAll<HandsComponent, CombatMovementComponent>();
    private readonly QueryDescription _bags = new QueryDescription().WithAll<InventoryGridComponent>().WithNone<CashBoxComponent>();
    private Entity _panel = Entity.Null, _bag = Entity.Null, _pending = Entity.Null;
    private bool _pendingClose;
    private readonly List<Entity> _cells = [];
    /// <summary>What is open is a cash box: there is no Alt-click at a machine.</summary>
    private bool _box;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -101;

    /// <summary>True when <paramref name="bag"/> is a loose, unworn, unheld bag resting in the world (e.g. a CorpseBag or dropped Bag).</summary>
    public static bool IsGroundBag(Entity bag) =>
        SkeletonHierarchy.IsAlive(bag) && bag.Has<InventoryGridComponent>() && !bag.Has<CashBoxComponent>() &&
        !bag.Has<ParentComponent>() &&
        (!bag.Has<ArmorPieceComponent>() || !SkeletonHierarchy.IsAlive(bag.Get<ArmorPieceComponent>().Wearer));

    public static bool Accessible(Entity owner, Entity bag) =>
        SkeletonHierarchy.IsAlive(bag) && bag.Has<InventoryGridComponent>() && bag.Get<InventoryGridComponent>().IsOpen &&
        (bag.Has<ArmorPieceComponent>() && bag.Get<ArmorPieceComponent>().Wearer == owner ||
         owner.Has<AdminGhostComponent>() && owner.Get<AdminGhostComponent>().Bag == bag ||
         HandsSystem.All(owner).Any(hand => HandsSystem.Held(hand) == bag) ||
         IsGroundBag(bag) && owner == bag);

    public static bool MayView(Entity actor, Entity owner, Entity bag)
    {
        if (!Accessible(owner, bag)) return false;
        var grid = bag.Get<InventoryGridComponent>();
        if (IsGroundBag(bag))
        {
            if (grid.OpenedBy != Entity.Null && grid.OpenedBy != actor) return false;
            return actor.Has<AdminGhostComponent>() || HandReachSystem.CloseEnough(actor,
                new PickupSource(bag, Entity.Null, null), SkeletonHierarchy.ComputeWorldMatrix(bag).GetTranslation());
        }
        return actor == owner
            ? grid.OpenedBy == Entity.Null || grid.OpenedBy == actor ||
              HandsSystem.All(actor).Any(h => HandsSystem.Held(h) == bag)
            : grid.OpenedBy == actor && HandReachSystem.CloseEnough(actor,
                new PickupSource(owner, Entity.Null, null), SkeletonHierarchy.ComputeWorldMatrix(bag).GetTranslation());
    }

    public bool UseCell(Entity actor, Entity owner, Entity bag, int x, int y)
    {
        if (HandReachSystem.Busy(actor) || !ActRules.CanAct(actor) || !MayView(actor, owner, bag)) return false;
        ref var grid = ref bag.Get<InventoryGridComponent>();
        var item = HandsSystem.Held(HandsSystem.Active(actor));
        if (grid.At(x, y) is { } stored)
        {
            var from = new PickupSource(owner, Entity.Null, null, PickupAction.GridTake, bag);
            return item == Entity.Null ? _reach.Grab(actor, stored.Item, from) : _reach.Interact(actor, stored.Item, from);
        }
        if ((actor != owner && !IsGroundBag(bag)) || item == Entity.Null || item == bag) return false;
        var size = item.Has<ItemComponent>() ? item.Get<ItemComponent>() : new ItemComponent();
        return grid.GridOf().Fits(x, y, size.CellsWide, size.CellsHigh) &&
            _reach.Interact(actor, bag, new PickupSource(owner, Entity.Null, null, PickupAction.GridStore), x, y);
    }

    /// <summary>Takes something out of the open cash box of the machine someone is at, or puts what they hold in it.</summary>
    public bool UseBox(Entity actor, Entity box, int x, int y)
    {
        if (!ActRules.CanAct(actor) || HandReachSystem.Busy(actor) || CashBoxSystem.OpenFor(Core.World, actor) != box) return false;
        var held = HandsSystem.Held(HandsSystem.Active(actor));
        if (box.Get<InventoryGridComponent>().At(x, y) is not { } stored) return held != Entity.Null && Store(actor, box, held, x, y);
        if (held != Entity.Null || !SkeletonHierarchy.IsAlive(stored.Item) || !_hands.Grip(actor, stored.Item, HandsSystem.SelectFree(actor, stored.Item))) return false;
        box.Get<InventoryGridComponent>().Remove(stored.Item);
        Show(stored.Item);
        return true;
    }

    [Event]
    public void OnUse(Entity<InventoryGridComponent> target, ref ItemInteractionEvent ev)
    {
        if (ev.Handled || target.Owner != ev.Target || !target.Comp.IsOpen ||
            ev.Source is { } source && source.Owner != ev.Actor && !IsGroundBag(target.Owner)) return;
        ev.Handled = Store(ev.Actor, target.Owner, ev.Tool, ev.X, ev.Y);
    }

    /// <summary>Puts what someone holds in a cell, or with none given in the first where it fits.</summary>
    public bool Store(Entity actor, Entity bag, Entity item, int x = -1, int y = -1)
    {
        if (item == bag) return false;
        bool adminGhost = actor.Has<AdminGhostComponent>();
        if (!adminGhost && (item.Has<ArmorPieceComponent>() || item.Has<InventoryGridComponent>() || item.Has<ContainerComponent>())) return false;
        ref var grid = ref bag.Get<InventoryGridComponent>();
        var size = item.Has<ItemComponent>() ? item.Get<ItemComponent>() : new ItemComponent();
        if (x < 0 && y < 0)
        {
            for (int row = 0; row < grid.Height && y < 0; row++)
                for (int col = 0; col < grid.Width; col++)
                    if (grid.GridOf().Fits(col, row, size.CellsWide, size.CellsHigh))
                    {
                        x = col;
                        y = row;
                        break;
                    }
        }
        if (!grid.Insert(item, x, y, size.CellsWide, size.CellsHigh)) return false;
        if (!_hands.LetGo(actor, item))
        {
            bag.Get<InventoryGridComponent>().Remove(item);
            return false;
        }
        Hide(item);
        return true;
    }

    /// <summary>What is in a bag isn't drawn (nor mesh-loaded until taken back out).</summary>
    public void Hide(Entity item)
    {
        if (!SkeletonHierarchy.IsAlive(item)) return;
        var stored = item.Has<StoredMeshComponent>() ? item.Get<StoredMeshComponent>() : new StoredMeshComponent();
        if (item.Has<RenderMeshComponent>())
        {
            stored.HasMesh = true;
            stored.Mesh = item.Get<RenderMeshComponent>();
            RemoveComponent<RenderMeshComponent>(item);
        }
        if (item.Has<LoadMeshComponent>())
        {
            stored.HasLoad = true;
            stored.Load = item.Get<LoadMeshComponent>();
            RemoveComponent<LoadMeshComponent>(item);
        }
        AddComponent(item, stored);
    }

    public void Show(Entity item)
    {
        if (!SkeletonHierarchy.IsAlive(item) || !item.Has<StoredMeshComponent>()) return;
        var stored = item.Get<StoredMeshComponent>();
        if (stored.HasMesh) AddComponent(item, stored.Mesh);
        if (stored.HasLoad) AddComponent(item, stored.Load);
        RemoveComponent<StoredMeshComponent>(item);
    }

    [Event]
    public void OnClick(ref WidgetClickedEvent ev)
    {
        if (ev.Action == "bag:cell") _pending = ev.Widget;
        else if (ev.Action == "bag:close") _pendingClose = true;
    }

    public override void Update(float deltaTime)
    {
        var clicked = _pending;
        bool closeRequested = _pendingClose;
        _pending = Entity.Null;
        _pendingClose = false;
        _box = false;
        if (_panel.IsAlive()) _panel.Get<WidgetComponent>().Visible = false;
        if (Input.IsGameplayBlockedByUi) return;
        var actor = Entity.Null;
        Core.World.Query(in _players, (Entity e) => { if (ConditionTagSystem.IsLocalPlayer(e)) actor = e; });
        var ghost = AdminGhostSystem.Find(Core.World);
        if (ghost != Entity.Null) actor = ghost;
        if (actor == Entity.Null) return;
        var bag = Entity.Null;
        var owner = Entity.Null;
        // The ghost's bag isn't worn armour; it is simply its own.
        if (ghost != Entity.Null && ghost.Get<AdminGhostComponent>().Bag is var own && MayView(ghost, ghost, own) &&
            own.Get<InventoryGridComponent>().IsOpen)
            (bag, owner) = (own, ghost);
        Core.World.Query(in _bags, (Entity candidate, ref InventoryGridComponent grid) =>
        {
            if (!grid.IsOpen) return;
            if (ghost != Entity.Null && candidate == ghost.Get<AdminGhostComponent>().Bag) return;
            Entity wearer;
            if (candidate.Has<ArmorPieceComponent>() && SkeletonHierarchy.IsAlive(candidate.Get<ArmorPieceComponent>().Wearer))
                wearer = candidate.Get<ArmorPieceComponent>().Wearer;
            else if (IsGroundBag(candidate))
            {
                wearer = candidate;
                // Auto-close a ground bag if whoever opened it walked out of reach.
                if (grid.OpenedBy == actor && !MayView(actor, candidate, candidate))
                {
                    grid.IsOpen = false;
                    grid.OpenedBy = Entity.Null;
                    return;
                }
            }
            else wearer = actor;
            // Don't let another worn bag shadow an open AdminGhostBag unless the ghost explicitly opened it.
            bool ghostOwnOpen = ghost != Entity.Null && bag == ghost.Get<AdminGhostComponent>().Bag;
            if (ghostOwnOpen && grid.OpenedBy != actor) return;
            if ((bag == Entity.Null || wearer != actor) && MayView(actor, wearer, candidate))
                (bag, owner) = (candidate, wearer);
        });
        if (CashBoxSystem.OpenFor(Core.World, actor) is var box && box != Entity.Null) (bag, owner, _box) = (box, actor, true);
        if (bag == Entity.Null) return;
        if (closeRequested && !_box)
        {
            ref var closeGrid = ref bag.Get<InventoryGridComponent>();
            closeGrid.IsOpen = false;
            closeGrid.OpenedBy = Entity.Null;
            return;
        }
        var data = bag.Get<InventoryGridComponent>();
        if (_bag != bag || !_panel.IsAlive() || _cells.Count != data.Width * data.Height)
        {
            if (_panel.IsAlive()) Proto.DespawnWidget(_panel);
            _bag = bag;
            _cells.Clear();
            _panel = Proto.SpawnWidget("BagGrid", layer: 6);
            if (!_panel.IsAlive()) return;
            bool compact = data.Width > 4 || data.Height > 4;
            float cellW = compact ? 64 : 72;
            float cellH = compact ? 36 : 46;
            float stepX = compact ? 68 : 76;
            float stepY = compact ? 40 : 50;
            float panelW = 16 + stepX * data.Width;
            float panelH = 44 + stepY * data.Height;
            if (_panel.Get<WidgetComponent>().Children is { Count: > 0 } parts)
            {
                if (_box) parts[0].Get<WidgetTextComponent>().Text = "CASH BOX    Click to store or take";
                else if (ghost != Entity.Null && bag == ghost.Get<AdminGhostComponent>().Bag)
                    parts[0].Get<WidgetTextComponent>().Text = "AGHOST BAG (B)    Click cells to store/take";
                else if (bag.Has<CorpseBagComponent>())
                {
                    var cb = bag.Get<CorpseBagComponent>();
                    string tag = cb.Faction != FactionId.Neutral ? $"{cb.Faction.ToString().ToUpperInvariant()} " : string.Empty;
                    parts[0].Get<WidgetTextComponent>().Text = $"{tag}CORPSE BAG    Click cells to take/store";
                }
                if (parts.Count > 1 && parts[1].Has<WidgetRectComponent>())
                    parts[1].Get<WidgetRectComponent>().Position = new Vector2(panelW - 32, 5);
            }
            _panel.Get<WidgetRectComponent>().Size = new Vector2(panelW, panelH);
            for (int i = 0; i < data.Width * data.Height; i++)
            {
                var cell = Proto.SpawnWidget("BagCell", parent: _panel);
                ref var rect = ref cell.Get<WidgetRectComponent>();
                rect.Position = new Vector2(10 + stepX * (i % data.Width), 36 + stepY * (i / data.Width));
                rect.Size = new Vector2(cellW, cellH);
                _cells.Add(cell);
            }
        }
        _panel.Get<WidgetComponent>().Visible = true;
        int index = _cells.IndexOf(clicked);
        if (index >= 0 && _box) UseBox(actor, bag, index % data.Width, index / data.Width);
        else if (index >= 0) UseCell(actor, owner, bag, index % data.Width, index / data.Width);
        for (int i = 0; i < _cells.Count; i++)
        {
            var entry = data.At(i % data.Width, i / data.Width);
            string label = "+";
            if (entry is { } slot && SkeletonHierarchy.IsAlive(slot.Item))
                label = ItemCellLabel(slot.Item);
            // An item with an icon is shown by it instead of by name.
            string icon = entry is { } held && SkeletonHierarchy.IsAlive(held.Item) && held.Item.Has<SpawnedFromComponent>()
                ? held.Item.Get<SpawnedFromComponent>().Prototype : string.Empty;
            // Coins look alike: how many there are and what one is worth says more.
            if (entry is { } money && CoinStackSystem.IsCoin(money.Item))
            {
                var worth = money.Item.Get<WorthComponent>();
                (icon, label) = (string.Empty, $"{money.Item.Get<CoinComponent>().Count} x {_worth.Write(worth.Amount, worth.Money)}");
            }
            if (!_cells[i].Has<WidgetImageComponent>()) _cells[i].Add(new WidgetImageComponent { Inset = 2 });
            _cells[i].Get<WidgetImageComponent>().Icon = icon;
            _cells[i].Get<WidgetTextComponent>().Text = icon.Length > 0 ? string.Empty : label;
        }
    }

    private static string ItemCellLabel(Entity item)
    {
        if (item.Has<WeaponItemComponent>() && !string.IsNullOrEmpty(item.Get<WeaponItemComponent>().Weapon))
            return item.Get<WeaponItemComponent>().Weapon;
        if (item.Has<BodyPartComponent>())
        {
            var part = item.Get<BodyPartComponent>();
            return part.Machine ? $"Cyber {part.Slot}" : part.Slot.ToString();
        }
        if (item.Has<ArmorPieceComponent>() && !string.IsNullOrEmpty(item.Get<ArmorPieceComponent>().Name))
            return item.Get<ArmorPieceComponent>().Name;
        if (item.Has<SpawnedFromComponent>() && !string.IsNullOrEmpty(item.Get<SpawnedFromComponent>().Prototype))
            return item.Get<SpawnedFromComponent>().Prototype;
        return $"#{item.Id}";
    }
}
