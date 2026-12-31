using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Cars;

/// <summary>
/// The integrity of the parts of cars and ships in percent: over a block of a car when that gets less, and with the console command
/// <c>integrity</c> for all that is near. <see cref="BoltSoundSystem"/> does it for chairs and machines.
/// </summary>
public sealed class IntegrityViewSystem : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    private static readonly QueryDescription Things = new QueryDescription().WithAll<TransformComponent>().WithAny<ChairComponent, MachineComponent>();
    /// <summary>How far (m) the command looks.</summary>
    private const float Near = 12f;

    public override void RegisterSystem() => _console.Commands.Register("integrity", "integrity", $"Lists the integrity of the chairs and machines within {Near} m.", List);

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
        if (lines.Count == 0) ctx.Print("Nothing is near.");
        foreach (var (_, text) in lines.OrderBy(l => l.Far)) ctx.Print(text);
    }
}
