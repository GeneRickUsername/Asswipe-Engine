using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Engine.Actions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Inventory;

/// <summary>
/// The item menu: while Interact (Alt) is held, the local player's carried items are listed (draw this one, stow that
/// one, stow what is in hand) and the number keys pick from the list. It replaces the old direct weapon hotkeys. The draw
/// takes the weapon's own draw time, as before. Hold Alt, press the number.
/// </summary>
public sealed class InteractionMenuSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -59;

    private static readonly GameAction[] KeyActions =
        { GameAction.Unarmed, GameAction.Slot1, GameAction.Slot2, GameAction.Slot3, GameAction.Slot4, GameAction.Slot5 };

    private static readonly QueryDescription Players = new QueryDescription().WithAll<LoadoutComponent, CombatActionComponent, CombatMovementComponent>();

    private Entity _menu = Entity.Null;
    private readonly Entity[] _lines = new Entity[6];

    /// <summary>The lines the menu showed last (tests and the console).</summary>
    public List<InteractionEntry> Entries { get; } = new();

    private Entity LocalPlayer()
    {
        Entity found = Entity.Null;
        Core.World.Query(in Players, (Entity e, ref CombatMovementComponent m) =>
        {
            if (found == Entity.Null && m.PlayerControlled) found = e;
        });
        return found;
    }

    public override void Update(float deltaTime)
    {
        bool open = InputActions.IsDown(GameAction.Interact);
        var player = open ? LocalPlayer() : Entity.Null;
        bool show = open && player != Entity.Null;
        if (show && !SkeletonHierarchy.IsAlive(_menu))
        {
            _menu = Proto.SpawnWidget("InteractionMenu", layer: 5);
            for (int i = 0; i < _lines.Length; i++) _lines[i] = Proto.FindWidget(_menu, "Line" + i);
        }
        if (SkeletonHierarchy.IsAlive(_menu)) _menu.Get<WidgetComponent>().Visible = show;
        if (!show) { Entries.Clear(); return; }

        ref var loadout = ref player.Get<LoadoutComponent>();
        var carried = new List<(string, float)>();
        for (int i = 0; i < loadout.Slots.Count; i++)
        {
            var w = loadout.Slots[i].IsValid ? Proto.TryIndex<CombatWeaponPrototype>(loadout.Slots[i].Id!) : null;
            bool gone = loadout.Thrown != null && i < loadout.Thrown.Length && loadout.Thrown[i];
            carried.Add((gone ? "(gone)" : w?.ID ?? "?", w?.DrawTime ?? 0.15f));
        }
        Entries.Clear();
        Entries.AddRange(InteractionMenu.Build(carried, loadout.Current));

        for (int i = 0; i < _lines.Length; i++)
        {
            if (!SkeletonHierarchy.IsAlive(_lines[i]) || !_lines[i].Has<WidgetTextComponent>()) continue;
            _lines[i].Get<WidgetTextComponent>().Text = i < Entries.Count ? $"{Entries[i].Key}  {Entries[i].Text}" : string.Empty;
        }

        for (int key = 0; key < KeyActions.Length; key++)
        {
            if (!InputActions.IsPressed(KeyActions[key])) continue;
            if (InteractionMenu.Pick(Entries, key) is not int target) continue;
            if (target >= 0 && loadout.Thrown != null && target < loadout.Thrown.Length && loadout.Thrown[target]) continue;
            player.Get<CombatActionComponent>().Intent.SwapTo = target;
        }
    }
}
