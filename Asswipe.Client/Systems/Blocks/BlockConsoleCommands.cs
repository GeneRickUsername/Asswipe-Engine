using System.Numerics;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Client.Context;
using Arch.Core.Extensions;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Reactions;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Blocks;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Client.Systems.Blocks;

/// <summary>
/// <c>block place &lt;id&gt;</c>, <c>block break</c>, <c>block door</c>, <c>block read</c> work on the block the camera looks at; <c>block air</c>
/// reads the air it is in. Single player only: online, blocks and air belong to the server.
/// </summary>
public sealed class BlockConsoleCommands : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private BlockGridSystem _blocks = default!;
    [Dependency] private RoomAirSystem _air = default!;
    [Dependency] private ReactionSystem _reactions = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    private const float Reach = 20f;

    public override void RegisterSystem() =>
        _console.Commands.Register("block", "block [place <id>|break|door|read|air|gas <id> <litres>|spark]", "Places or breaks the block you look at, opens or shuts a door block, reads its heat and damage, or reads the air where you are, adds gas to it or makes a spark.", Run);

    private void Run(ConsoleContext ctx)
    {
        if (_network.IsConnected) { ctx.Error("Online, blocks and air belong to the server."); return; }
        string verb = ctx.Args.Length > 0 ? ctx.Args[0].ToLowerInvariant() : "air";
        if (verb == "air") { Air(ctx); return; }
        if (verb is "gas" or "spark")
        {
            var place = RenderFrameContext.CameraPosition;
            if (_air.ZoneAt(place) is not { } here) ctx.Error("Not in a room.");
            else if (verb == "spark") ctx.Print(_reactions.Start(here, "Spark") ? "It catches fire." : "Nothing here burns.");
            else if (ctx.Args.Length < 3 || Proto.TryIndex<FluidPrototype>(ctx.Args[1]) is not { State: SubstanceState.Gas } || !float.TryParse(ctx.Args[2], out float litres)) ctx.Error("block gas <id> <litres>");
            else ctx.Success($"{here.Gas.Add(ctx.Args[1], litres):0} L of {ctx.Args[1]}.");
            return;
        }
        if (!_blocks.Raycast(RenderFrameContext.CameraPosition, RenderFrameContext.CameraForward, Reach, out var grid, out var cell, out var side))
        {
            ctx.Error("No block there.");
            return;
        }
        switch (verb)
        {
            case "place":
                if (ctx.Args.Length < 2 || Core.Blocks.Find(ctx.Args[1]) == null)
                {
                    ctx.Error($"Blocks: {string.Join(", ", Proto.EnumeratePrototypes<BlockPrototype>().Select(b => b.ID))}.");
                    return;
                }
                var at = cell.Next(side);
                if (_blocks.Place(grid, at, ctx.Args[1], side.Opposite())) ctx.Success($"{ctx.Args[1]} at {at.X}, {at.Y}, {at.Z}.");
                else ctx.Error("That cell is taken.");
                return;
            case "break":
                _blocks.Break(grid, cell);
                ctx.Success($"Broke the block at {cell.X}, {cell.Y}, {cell.Z}.");
                return;
            case "door":
                if (!_blocks.TryGrid(grid, out var blocks) || !_blocks.SetOpen(grid, cell, !blocks[cell].Open)) ctx.Error("That is not a door.");
                else ctx.Success(blocks[cell].Open ? "Opened." : "Shut.");
                return;
            case "read":
                if (!_blocks.TryGrid(grid, out var read) || !grid.Has<PatchMapComponent>() || grid.Get<PatchMapComponent>().Map.At(cell) is not { } patch) { ctx.Error("Nothing known of it."); return; }
                double push = BlockStress.On(patch, grid.Get<AirMapComponent>().Map, _air.Around(grid.Get<BlockAirComponent>()), _air.Settings.StandardPressure);
                ctx.Print($"{read.IdOf(read[cell])}: {patch.Temperature:0.0} C in a patch of {patch.Cells.Count}, {read.IntegrityAt(cell) * 100:0}% whole, {push:0} of {BlockStress.Holds(patch.Kind, patch.Temperature):0} kPa.");
                return;
            default:
                ctx.Error("block [place <id>|break|door|read|air|gas <id> <litres>|spark]");
                return;
        }
    }

    private void Air(ConsoleContext ctx)
    {
        var zone = _air.ZoneAt(RenderFrameContext.CameraPosition);
        var room = _air.RoomAt(RenderFrameContext.CameraPosition);
        if (zone == null || room == null) { ctx.Print("Outside: not in a room."); return; }
        float standard = _air.Settings.StandardPressure;
        string gases = string.Join(", ", zone.Gas.Litres.Select(g => $"{g.Key} {zone.Pressure(g.Key, standard):0.0} kPa"));
        ctx.Print($"Here: {zone.Pressure(standard):0.0} kPa ({(gases.Length > 0 ? gases : "vacuum")}), {zone.Gas.Temperature:0.0} C.");
        ctx.Print($"Room: {room.Volume} m3, {room.Pressure(standard):0.0} kPa on average{(room.Holed ? ", with a hole" : "")}.");
    }
}
