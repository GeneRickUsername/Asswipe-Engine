using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Systems.Spills;

namespace Asswipe.Client.Systems.Spills;

/// <summary><c>spill [clear|pour &lt;who&gt; &lt;fluid&gt; [litres]]</c>, in single player.</summary>
public sealed class SpillConsoleCommands : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private CombatConsoleCommands _combat = default!;
    [Dependency] private SpillSystem _spills = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    /// <summary>How far up (m) from the feet the pouring starts.</summary>
    private const float From = 1f;

    public override void RegisterSystem() => _console.Commands.Register("spill", "spill [clear|pour <who> <fluid> [litres]]",
        "What is spilled and how much, clears it, or pours a fluid at a character's feet.", Run);

    private void Run(ConsoleContext ctx)
    {
        if (_network.IsConnected) { ctx.Error("The server keeps the mess: this only works in single player."); return; }
        switch (ctx.Args.Length > 0 ? ctx.Args[0].ToLowerInvariant() : string.Empty)
        {
            case "clear":
                _spills.Clear();
                ctx.Success("All clean.");
                return;
            case "pour":
                if (ctx.Args.Length < 3) { ctx.Error("spill pour <who> <fluid> [litres]"); return; }
                if (!_combat.TryGetTarget(ctx, 1, out var who)) return;
                if (Proto.TryIndex<FluidPrototype>(ctx.Args[2]) == null) { ctx.Error($"No fluid '{ctx.Args[2]}'."); return; }
                float litres = CombatConsoleCommands.ParseFloat(ctx, 3, 0.25f);
                var at = who.Get<TransformComponent>().WorldMatrix.GetTranslation();
                Vector3 normal = Vector3.UnitY;
                if (Core.WorldQuery is { } world && world.RaycastWorld(at + new Vector3D<double>(0, From, 0), -Vector3.UnitY, From * 5f, out var hit))
                    (at, normal) = (at + new Vector3D<double>(0, From - hit.Distance, 0), hit.Normal);
                if (_spills.Pour(at, normal, ctx.Args[2], litres) is { } patch) ctx.Success($"Poured {litres:0.###} L of {ctx.Args[2]}: {Describe(patch)}");
                else ctx.Error("That can't be poured.");
                return;
        }
        foreach (var (grid, map) in _spills.All())
        {
            ctx.Print($"{(grid == Entity.Null ? "Open world" : $"Grid #{grid.Id}")}: {map.Total:0.###} L in {map.Patches.Count} patches, {map.Lost:0.###} L fell out.");
            foreach (var p in map.Patches.OrderByDescending(p => p.Holds.Total).Take(8)) ctx.Print($"  {Describe(p)}");
        }
    }

    private static string Describe(SpillPatch p) =>
        $"{p.Against} of ({p.Cell.X}, {p.Cell.Y}, {p.Cell.Z}), {p.Holds.Temperature:0} C: {string.Join(", ", p.Holds.Litres.OrderByDescending(l => l.Value).Select(l => $"{l.Key} {l.Value:0.###} L"))}";
}
