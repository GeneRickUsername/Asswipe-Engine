using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Pipes;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Pipes;
using Asswipe.Shared.Components.Pipes;
using Asswipe.Shared.Components.Power;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Pipes;

namespace Asswipe.Client.Systems.Pipes;

/// <summary>
/// <c>pipe</c> works on the cell in front of the block the camera looks at, or with <c>in</c> at the end on that block's own
/// cell. A valve or pump faces the way the camera looks, a vent away from the block. Single player only.
/// </summary>
public sealed class PipeConsoleCommands : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private BlockGridSystem _blocks = default!;
    [Dependency] private PipeSystem _pipes = default!;
    [Dependency] private RoomAirSystem _air = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    private const float Reach = 20f;
    private const string Usage = "pipe [place <id>|break|switch|read] [in]";

    public override void RegisterSystem() =>
        _console.Commands.Register("pipe", Usage, "Places, breaks, switches or reads the pipes in the cell you look at; `in` means inside the block.", Run);

    private void Run(ConsoleContext ctx)
    {
        if (_network.IsConnected) { ctx.Error("Online, pipes belong to the server."); return; }
        if (!_blocks.Raycast(RenderFrameContext.CameraPosition, RenderFrameContext.CameraForward, Reach, out var ship, out var cell, out var side))
        {
            ctx.Error("No block there.");
            return;
        }
        bool inside = ctx.Args.Length > 1 && ctx.Args[^1].Equals("in", StringComparison.OrdinalIgnoreCase);
        if (!inside) cell = cell.Next(side);
        string verb = ctx.Args.Length > 0 ? ctx.Args[0].ToLowerInvariant() : "read";
        if (verb == "place")
        {
            if (ctx.Args.Length < 2 || _pipes.Find(ctx.Args[1]) is not { } kind)
            {
                ctx.Error($"Parts: {string.Join(", ", Proto.EnumeratePrototypes<PipePartPrototype>().Select(p => p.ID))}.");
                return;
            }
            var facing = kind.VentArea > 0f ? side : BlockSides.Nearest(System.Numerics.Vector3.Transform(RenderFrameContext.CameraForward,
                System.Numerics.Quaternion.Inverse(ship.Get<Asswipe.Shared.Components.TransformComponent>().Rotation)));
            if (_pipes.Place(ship, cell, kind.ID, facing)) ctx.Success($"{kind.ID} at {cell.X}, {cell.Y}, {cell.Z}, facing {facing}.");
            else ctx.Error("There is a pipe for that there already.");
            return;
        }

        var parts = !ship.Has<PipeGridComponent>() ? [] : Enum.GetValues<SubstanceState>().Select(s => ship.Get<PipeGridComponent>().Grid.At(cell, s)).OfType<PipePart>().ToList();
        if (parts.Count == 0) { ctx.Error("No pipes there."); return; }
        foreach (var part in parts)
            switch (verb)
            {
                case "break":
                    _pipes.Break(ship, cell, part.Carries);
                    ctx.Success($"Broke the {part.Part}.");
                    break;
                case "switch":
                    _pipes.Switch(ship, cell, part.Carries, !part.On);
                    ctx.Success($"{part.Part}: {(part.On ? "on" : "off")}.");
                    break;
                case "read":
                    Read(ctx, ship, part);
                    break;
                default:
                    ctx.Error(Usage);
                    return;
            }
    }

    private void Read(ConsoleContext ctx, Entity ship, PipePart part)
    {
        if (!ship.Has<PipeMapComponent>() || ship.Get<PipeMapComponent>().Map.NetOf(part) is not { } net) return;
        string holds = string.Join(", ", net.Gas.Litres.Concat(net.Rest.Litres).Select(l => $"{l.Key} {l.Value:0.##} L"));
        ctx.Print($"{part.Part} ({(part.On ? "on" : "off")}): a {net.Carries} net of {net.Parts.Count} parts and {net.Volume:0} L, {net.Pressure(_air.Settings.StandardPressure):0.0} kPa, {net.Temperature:0.0} C. {(holds.Length > 0 ? holds : "Empty")}.");
        if (_pipes.Find(part.Part) is { Passes: > 0f } && ship.Has<ShipPowerComponent>() && ship.Get<ShipPowerComponent>() is var power)
            ctx.Print($"The generators here can make {power.CouldMake:0.0} kW, and {power.Wanted:0.0} kW is asked for.");
    }
}
