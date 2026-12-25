using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Blocks;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Cars;

/// <summary>
/// The integrity of the parts of cars and ships in percent: over a block of a car when that gets less, and with the console command
/// <c>integrity</c> for all that is near. <see cref="BoltSoundSystem"/> does it for chairs and machines.
/// </summary>
public sealed class IntegrityViewSystem : EntitySystem
{
    [Dependency] private DamageNumberSystem _numbers = default!;
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    private static readonly QueryDescription Things = new QueryDescription().WithAll<TransformComponent>().WithAny<ChairComponent, MachineComponent>();
    private static readonly QueryDescription Grids = new QueryDescription().WithAll<BlockGridComponent, TransformComponent>();
    /// <summary>How far (m) the command looks.</summary>
    private const float Near = 12f;

    public override void RegisterSystem() => _console.Commands.Register("integrity", "integrity", $"Lists the integrity of the chairs, machines and damaged blocks within {Near} m.", List);

    [Event]
    public void OnDamaged(Entity<BlockGridComponent> grid, ref BlockDamagedEvent ev)
    {
        int slot = _spaces.SlotOf(grid.Owner);
        if (_spaces.EntityOf(slot) is var space && (space == Entity.Null || !space.Has<CarComponent>())) return;
        if (Seen(slot, BlockGridSystem.ToWorld(grid.Owner.Get<TransformComponent>(), ev.Cell.Center)) is { } at) _numbers.PopIntegrity(grid.Owner, at, ev.Integrity);
    }

    /// <summary>Where a point of some space is in the one the camera is in.</summary>
    private Vector3D<double>? Seen(int slot, Vector3D<double> at) => _ships.Between(slot, _spaces.SlotAt(RenderFrameContext.Eye), out var pose) ? pose.Of(at) : null;

    private void List(ConsoleContext ctx)
    {
        var eye = RenderFrameContext.Eye;
        var lines = new List<(double Far, string Text)>();
        void Add(Entity of, Vector3D<double> at, string name, double whole)
        {
            if (Seen(_spaces.SlotOf(of), at) is { } there && (there - eye).Length is var far && far <= Near) lines.Add((far, $"{name}: {whole * 100:0}%, {far:0.0} m away"));
        }
        Core.World.Query(in Things, (Entity e, ref TransformComponent t) =>
            Add(e, t.Position, e.Has<ChairComponent>() ? "Chair" : "Machine", e.Has<BoltedComponent>() ? e.Get<BoltedComponent>().Integrity : 1.0));
        Core.World.Query(in Grids, (Entity e, ref BlockGridComponent g, ref TransformComponent t) =>
        {
            foreach (var (cell, block) in CarLayout.Blocks(g.Grid))
                if (g.Grid.IntegrityAt(cell) is var whole and < 1.0) Add(e, BlockGridSystem.ToWorld(t, cell.Center), g.Grid.IdOf(block), whole);
        });
        if (lines.Count == 0) ctx.Print("Nothing is near.");
        foreach (var (_, text) in lines.OrderBy(l => l.Far)) ctx.Print(text);
    }
}
