using Asswipe.Client.Services;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Components.Items;
using Asswipe.Shared.Data.Items;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Tools;

namespace Asswipe.Client.Systems.Items;

/// <summary><c>item &lt;who&gt; [quality &lt;-2..2&gt;]</c>: what someone holds is good for, and how well it is made. In single player.</summary>
public sealed class ItemConsoleCommands : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private CombatConsoleCommands _combat = default!;
    [Dependency] private ToolSystem _tools = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    private const string Usage = "item <who> [quality <-2..2>]";

    public override void RegisterSystem() => _console.Commands.Register("item", Usage, "What the thing in someone's hand is good for, or how well it is made.", Run);

    private void Run(ConsoleContext ctx)
    {
        if (ctx.Args.Length < 1) { ctx.Error(Usage); return; }
        if (!_combat.TryGetTarget(ctx, 0, out var who)) return;
        var item = HandsSystem.Held(HandsSystem.Active(who));
        if (ctx.Args.Length > 1)
        {
            if (_network.IsConnected) { ctx.Error("This only works in single player."); return; }
            if (item == Entity.Null) { ctx.Error("There is nothing in that hand."); return; }
            if (ctx.Args[1] != "quality" || ctx.Args.Length < 3 || !int.TryParse(ctx.Args[2], out int quality)) { ctx.Error(Usage); return; }
            AddComponent(item, new ItemQualityComponent { Quality = Math.Clamp(quality, ItemQuality.Worst, ItemQuality.Best) });
        }
        var tool = _tools.Of(item);
        string good = tool.Ratings.Count == 0 ? "no tool" : string.Join(", ", tool.Ratings.OrderByDescending(r => r.Value).Select(r => $"{r.Key} {r.Value}"));
        ctx.Print(item == Entity.Null ? $"A bare hand: {good}." : $"{ItemQuality.Name(ItemQuality.Of(item))}: {good}.");
    }
}
