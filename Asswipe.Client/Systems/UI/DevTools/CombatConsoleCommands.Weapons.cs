using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.UI.DevTools;

public sealed partial class CombatConsoleCommands
{
    [Dependency] private CombatActionSystem _actions = default!;
    [Dependency] private WieldSystem _wield = default!;

    partial void RegisterWeaponCommands()
    {
        _console.Commands.Register("weapon", "weapon <entity|player|rig> [slot index|next|unarmed|<weapon id>]",
            "Show a character's loadout, or swap weapons (a weapon id not in the loadout replaces the current slot).", Weapon);
        _console.Commands.Register("attack", "attack <entity|player|rig> [light|heavy|throw|fire|reload]",
            "Make a character attack with what it holds (light/heavy combo, throw, fire, reload).", Attack);
        _console.Commands.Register("block", "block <entity|player|rig> <on|off|duck|stand>", "Raise or lower a character's guard, or duck.", Block);
    }

    private void Weapon(ConsoleContext ctx)
    {
        if (!TryGetTarget(ctx, 0, out var e)) return;
        if (!e.Has<HandsComponent>() || !e.Has<CombatActionComponent>()) { ctx.Error($"#{e.Id} has no Loadout/CombatAction."); return; }
        ref var a = ref e.Get<CombatActionComponent>();
        if (ctx.Args.Length < 2)
        {
            string held = _wield.WieldedId(e) ?? "-";
            foreach (var (id, draw, ammo) in _wield.CarriedWeapons(e))
                ctx.Success($"{(id == held ? ">" : " ")} {id} x{ammo} (draw {draw:0.00} s)");
            var offId = HandsComponent.OffhandOf(e);
            ctx.Success($"{(held == "-" ? ">" : " ")} unarmed: {HandsComponent.UnarmedOf(e).Id}   offhand: {(offId.IsValid ? offId.Id : "-")}   state: {a.State}");
            return;
        }
        string arg = ctx.Args[1];
        if (arg.Equals("unarmed", StringComparison.OrdinalIgnoreCase) || arg.Equals("stow", StringComparison.OrdinalIgnoreCase)) _wield.RequestStow(e);
        else
        {
            var w = Proto.TryIndex<CombatWeaponPrototype>(arg);
            if (w == null) { ctx.Error($"Unknown weapon '{arg}'. Known: {string.Join(", ", Proto.EnumeratePrototypes<CombatWeaponPrototype>().Select(p => p.ID))}"); return; }
            if (!_wield.RequestDraw(e, w.ID))
            {
                // Not carried: give it to the fighter (a console convenience), then draw it.
                _wield.CarryWeapon(e, w.ID);
                _wield.RequestDraw(e, w.ID);
            }
        }
        ctx.Success($"#{e.Id} swapping.");
    }

    private void Attack(ConsoleContext ctx)
    {
        if (!TryGetTarget(ctx, 0, out var e)) return;
        if (!e.Has<CombatActionComponent>()) { ctx.Error($"#{e.Id} has no CombatAction."); return; }
        ref var a = ref e.Get<CombatActionComponent>();
        switch (ctx.Args.Length > 1 ? ctx.Args[1].ToLowerInvariant() : "light")
        {
            case "heavy": a.Intent.Heavy = true; break;
            case "throw": a.Intent.Throw = true; break;
            case "reload": a.Intent.Reload = true; break;
            default: a.Intent.Attack = true; break;
        }
        ctx.Success($"#{e.Id} {a.State} with {_actions.CurrentWeapon(e)?.ID ?? "nothing"}.");
    }

    private void Block(ConsoleContext ctx)
    {
        if (!TryGetTarget(ctx, 0, out var e)) return;
        if (!e.Has<CombatActionComponent>()) { ctx.Error($"#{e.Id} has no CombatAction."); return; }
        ref var a = ref e.Get<CombatActionComponent>();
        switch (ctx.Args.Length > 1 ? ctx.Args[1].ToLowerInvariant() : "on")
        {
            case "off": a.Intent.Block = false; break;
            case "duck": a.Intent.Duck = true; break;
            case "stand": a.Intent.Duck = false; break;
            default: a.Intent.Block = true; break;
        }
        ctx.Success($"#{e.Id} block {a.Intent.Block} duck {a.Intent.Duck}.");
    }
}
