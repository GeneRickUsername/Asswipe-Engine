using Arch.Core.Extensions;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Pipes;
using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Events.Blocks;
using Asswipe.Shared.Events.Reactions;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Pipes;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Reactions;

/// <summary>Runs reactions in the rooms and pipes of every grid with air. Those in bodies run with their fluids.</summary>
public sealed class ReactionSystem : EntitySystem
{
    [Dependency] private RoomAirSystem _air = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -141; // after everything that moves gas and heat

    private static readonly QueryDescription Grids = new QueryDescription().WithAll<AirMapComponent, BlockGridComponent>();

    private readonly List<Entity> _scratch = new();
    private readonly List<(Entity Grid, ReactionEvent Event)> _ran = new();
    private float _waiting;
    private bool _checked;

    public override void Update(float deltaTime)
    {
        float step = MathF.Max(_air.Settings.ReactionSeconds, 0.01f);
        for (_waiting += deltaTime; _waiting >= step; _waiting -= step) Step(step);
    }

    private void Step(float seconds)
    {
        if (!_checked)
        {
            foreach (string problem in Core.Reactions.Problems) LogWarning(problem);
            _checked = true;
        }
        _scratch.Clear();
        Core.World.Query(in Grids, (Entity e) => _scratch.Add(e));
        double standard = _air.Settings.StandardPressure;
        foreach (var e in _scratch)
        {
            _ran.Clear();
            foreach (var zone in e.Get<AirMapComponent>().Map.Zones)
            {
                var falls = new GasMix(Core.Substances, zone.Gas.Temperature);
                var mix = new ReactiveZone(zone, Core.Substances, falls, standard);
                Reactor.Step(mix, zone.Reacting, Core.Reactions, standard, seconds, (reaction, _) =>
                    _ran.Add((e, new ReactionEvent(zone.Middle, reaction.Kind.ID, seconds, (float)mix.Temperature, (float)mix.Pressure))));
                if (falls.Total <= 0.0) continue;
                var spill = new SpillEvent(zone.Middle, falls);
                EventBus.Raise(e, ref spill);
            }
            if (e.Has<PipeMapComponent>())
                foreach (var net in e.Get<PipeMapComponent>().Map.Nets)
                    Reactor.Step(new ReactiveNet(net, standard), net.Reacting, Core.Reactions, standard, seconds);
            foreach (var (grid, ev) in _ran)
            {
                var raised = ev;
                EventBus.Raise(grid, ref raised);
            }
        }
    }

    /// <summary>Sets off what can start with this (Spark) in the air of a zone. False when nothing there does.</summary>
    public bool Start(AirZone zone, string with) =>
        Reactor.Start(new ReactiveZone(zone, Core.Substances, new GasMix(Core.Substances), _air.Settings.StandardPressure), zone.Reacting, Core.Reactions, with);

    /// <summary>The same inside a pipe.</summary>
    public bool Start(PipeNet net, string with) =>
        Reactor.Start(new ReactiveNet(net, _air.Settings.StandardPressure), net.Reacting, Core.Reactions, with);
}
