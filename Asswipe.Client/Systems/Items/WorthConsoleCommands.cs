using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Economy;
using Asswipe.Shared.Systems.Economy;

namespace Asswipe.Client.Systems.Items;

/// <summary><c>worth &lt;who&gt;</c>: what someone holds is worth, in its own money and in every other.</summary>
public sealed class WorthConsoleCommands : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private CombatConsoleCommands _combat = default!;
    [Dependency] private WorthSystem _worth = default!;

    private const string Usage = "worth <who>";

    public override void RegisterSystem() => _console.Commands.Register("worth", Usage, "What the thing in someone's hand is worth, in every money.", Run);

    private void Run(ConsoleContext ctx)
    {
        if (ctx.Args.Length < 1) { ctx.Error(Usage); return; }
        if (!_combat.TryGetTarget(ctx, 0, out var who)) return;
        var item = HandsSystem.Held(HandsSystem.Active(who));
        if (item == Entity.Null) { ctx.Error("There is nothing in that hand."); return; }
        var worth = _worth.Of(item);
        var others = Proto.EnumeratePrototypes<MoneyPrototype>().Where(m => m.ID != worth.Money.Id).Select(m => _worth.Write(_worth.Convert(worth, m.ID), m.ID));
        ctx.Print(string.Join(", or ", others.Prepend(_worth.Write(worth.Amount, worth.Money))));
    }
}
