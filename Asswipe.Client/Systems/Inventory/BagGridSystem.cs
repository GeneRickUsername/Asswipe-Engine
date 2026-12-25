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
    private readonly QueryDescription _bags = new QueryDescription().WithAll<InventoryGridComponent, ArmorPieceComponent>();
    private Entity _panel = Entity.Null, _bag = Entity.Null, _pending = Entity.Null;
    private readonly List<Entity> _cells = [];
    /// <summary>What is open is a cash box: there is no Alt-click at a machine.</summary>
    private bool _box;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -101;

    public static bool Accessible(Entity owner, Entity bag) =>
        SkeletonHierarchy.IsAlive(bag) && bag.Has<InventoryGridComponent>() && bag.Get<InventoryGridComponent>().IsOpen &&
        (bag.Has<ArmorPieceComponent>() && bag.Get<ArmorPieceComponent>().Wearer == owner ||
         owner.Has<AdminGhostComponent>() && owner.Get<AdminGhostComponent>().Bag == bag ||
         HandsSystem.All(owner).Any(hand => HandsSystem.Held(hand) == bag));

    public static bool MayView(Entity actor, Entity owner, Entity bag) => Accessible(owner, bag) &&
        (actor == owner
            ? bag.Get<InventoryGridComponent>().OpenedBy == Entity.Null || bag.Get<InventoryGridComponent>().OpenedBy == actor ||
              HandsSystem.All(actor).Any(h => HandsSystem.Held(h) == bag)
            : bag.Get<InventoryGridComponent>().OpenedBy == actor && HandReachSystem.CloseEnough(actor,
                new PickupSource(owner, Entity.Null, null), SkeletonHierarchy.ComputeWorldMatrix(bag).GetTranslation()));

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
        if (actor != owner || item == Entity.Null || item == bag) return false;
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
            ev.Source is { } source && source.Owner != ev.Actor) return;
        ev.Handled = Store(ev.Actor, target.Owner, ev.Tool, ev.X, ev.Y);
    }

    /// <summary>Puts what someone holds in a cell, or with none given in the first where it fits.</summary>
    public bool Store(Entity actor, Entity bag, Entity item, int x = -1, int y = -1)
    {
        if (item == bag || item.Has<ArmorPieceComponent>() || item.Has<InventoryGridComponent>() || item.Has<ContainerComponent>()) return false;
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

    /// <summary>What is in a bag isn't drawn.</summary>
    public void Hide(Entity item)
    {
        if (!item.Has<RenderMeshComponent>()) return;
        AddComponent(item, new StoredMeshComponent { Mesh = item.Get<RenderMeshComponent>() });
        RemoveComponent<RenderMeshComponent>(item);
    }

    public void Show(Entity item)
    {
        if (!item.Has<StoredMeshComponent>()) return;
        AddComponent(item, item.Get<StoredMeshComponent>().Mesh);
        RemoveComponent<StoredMeshComponent>(item);
    }

    [Event]
    public void OnClick(ref WidgetClickedEvent ev)
    {
        if (ev.Action == "bag:cell" && (_box || InputActions.IsDown(GameAction.Interact))) _pending = ev.Widget;
    }

    public override void Update(float deltaTime)
    {
        var clicked = _pending;
        _pending = Entity.Null;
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
        Core.World.Query(in _bags, (Entity candidate, ref InventoryGridComponent grid, ref ArmorPieceComponent armor) =>
        {
            if (!grid.IsOpen) return;
            var wearer = armor.Wearer == Entity.Null ? actor : armor.Wearer;
            if ((bag == Entity.Null || wearer != actor) && MayView(actor, wearer, candidate))
                (bag, owner) = (candidate, wearer);
        });
        if (CashBoxSystem.OpenFor(Core.World, actor) is var box && box != Entity.Null) (bag, owner, _box) = (box, actor, true);
        if (bag == Entity.Null) return;
        var data = bag.Get<InventoryGridComponent>();
        if (_bag != bag || !_panel.IsAlive())
        {
            if (_panel.IsAlive()) Proto.DespawnWidget(_panel);
            _bag = bag;
            _cells.Clear();
            _panel = Proto.SpawnWidget("BagGrid", layer: 6);
            if (!_panel.IsAlive()) return;
            if (_box && _panel.Get<WidgetComponent>().Children is { Count: > 0 } parts) parts[0].Get<WidgetTextComponent>().Text = "CASH BOX    Click to store or take";
            _panel.Get<WidgetRectComponent>().Size = new Vector2(16 + 76 * data.Width, 44 + 50 * data.Height);
            for (int i = 0; i < data.Width * data.Height; i++)
            {
                var cell = Proto.SpawnWidget("BagCell", parent: _panel);
                ref var rect = ref cell.Get<WidgetRectComponent>();
                rect.Position = new Vector2(10 + 76 * (i % data.Width), 36 + 50 * (i / data.Width));
                rect.Size = new Vector2(72, 46);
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
                label = slot.Item.Has<WeaponItemComponent>() ? slot.Item.Get<WeaponItemComponent>().Weapon : $"#{slot.Item.Id}";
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
}
