using System.Globalization;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Client.Systems.Movement;

/// <summary>The <c>space</c> console command: opens maps as spaces and goes between them.</summary>
public sealed class SpaceConsoleCommands : EntitySystem
{
    private const string Usage = "Usage: space [open <map> | go <number> | close <number>]";

    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private SinglePlayerSystem _game = default!;
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private SpaceSystem _spaces = default!;

    public override void RegisterSystem() => _console.Commands.Register("space", "space [open <map> | go <number> | close <number>]",
        "Lists the spaces, loads a map as another one, goes to one (0 is where you started) or takes one away.", Run);

    private void Run(ConsoleContext ctx)
    {
        if (ctx.Args.Length == 0)
        {
            foreach (int slot in _spaces.Map.Open)
                if (_spaces.EntityOf(slot) is var e && e != Entity.Null) ctx.Print($"{slot}: {e.Get<MapEntityComponent>().MapId}");
            return;
        }
        if (_network.IsConnected) { ctx.Error("This only works in single player."); return; }
        if (ctx.Args.Length < 2) { ctx.Error(Usage); return; }
        if (ctx.Args[0] == "open")
        {
            int made = _spaces.Open(ctx.Args[1], mapInit: true, out string error);
            if (made < 0) ctx.Error(error); else ctx.Success($"{ctx.Args[1]} is space {made}. Go there with: space go {made}");
            return;
        }
        if (!int.TryParse(ctx.Args[1], CultureInfo.InvariantCulture, out int number) || _spaces.EntityOf(number) == Entity.Null) { ctx.Error($"There is no space {ctx.Args[1]}."); return; }
        switch (ctx.Args[0])
        {
            case "go" when _game.PlayerEntity is var player && player != Entity.Null && player.IsAlive():
                _spaces.Cross(player, _maps.FindSpawn(SpawnKind.Player, number).Position, System.Numerics.Quaternion.Identity);
                break;
            case "close" when _spaces.Close(number): ctx.Success($"Space {number} is gone."); break;
            case "close": ctx.Error("That one can't be closed while someone is in it."); break;
            default: ctx.Error(Usage); break;
        }
    }
}
