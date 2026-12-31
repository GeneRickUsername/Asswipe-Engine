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

    [Dependency] private SolarSystemSystem _solar = default!;

    public override void RegisterSystem()
    {
        _console.Commands.Register("where", "where", "Where you are on every level: patch, space, planet and sun.", Where);
        _console.Commands.Register("space", "space [open <map> | go <number> | close <number>]",
        "Lists the spaces, loads a map as another one, goes to one (0 is where you started) or takes one away.", Run);
    }

    private void Where(ConsoleContext ctx)
    {
        if (_game.PlayerEntity is var player && (player == Entity.Null || !player.IsAlive())) { ctx.Error("You have no body."); return; }
        var t = player.Get<TransformComponent>();
        int slot = _spaces.SlotAt(t.Position);
        var (at, patch) = (t.Position - _spaces.Map.Middle(slot), t.Place);
        ctx.Print(string.Create(CultureInfo.InvariantCulture, $"Patch {patch.X} {patch.Y} {patch.Z}: {patch.Offset.X:0.000} {patch.Offset.Y:0.000} {patch.Offset.Z:0.000} m from its middle"));
        ctx.Print(string.Create(CultureInfo.InvariantCulture, $"Space {slot}: {at.X:0.000} {at.Y:0.000} {at.Z:0.000} m from its middle"));
        if (!_solar.TryLevels(t.Position, out var system, out var place, out double time)) { ctx.Print("This space doesn't say which planet it is on."); return; }
        var body = system.Bodies[place.Body];
        ctx.Print(string.Create(CultureInfo.InvariantCulture, $"{body.Id}: {place.At.Length / 1000.0 - body.Radius:0.000} km over its ground"));
        ctx.Print(string.Create(CultureInfo.InvariantCulture, $"{system.Bodies[0].Id}: {system.FromSun(place, time).Length / 1000.0:0} km away"));
    }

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
