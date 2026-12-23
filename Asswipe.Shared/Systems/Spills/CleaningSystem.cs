using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Blocks;

namespace Asswipe.Shared.Systems.Spills;

/// <summary>
/// Mops, brooms, shovels and buckets at work (<see cref="Cleaning"/>), and reactions in what they hold. It runs where the
/// world does: on the server, or in single player.
/// </summary>
public sealed class CleaningSystem : EntitySystem
{
    [Dependency] private SpillSystem _spills = default!;
    [Dependency] private RoomAirSystem _air = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -138; // after the spills

    private static readonly QueryDescription Filled = new QueryDescription().WithAll<FluidVesselComponent>();

    private readonly List<Entity> _scratch = new();
    private Cleaning? _cleaning;
    private float _react;

    /// <summary>Off on a client of a server, which does all this.</summary>
    public bool Runs { get; set; } = true;

    private Cleaning Cleaning => _cleaning ??= new Cleaning(Core.Substances, _spills.Place);

    /// <summary>Draws a tool over a surface.</summary>
    public bool Stroke(Entity tool, in CleaningStroke stroke)
    {
        if (!tool.Has<CleaningToolComponent>()) return false;
        var kind = tool.Get<CleaningToolComponent>();
        bool holds = tool.Has<FluidVesselComponent>();
        if (!holds && kind.Kind != CleaningKind.Broom) return false;
        if (!tool.Has<ScoopingComponent>()) AddComponent(tool, new ScoopingComponent());
        var vessel = holds ? tool.Get<FluidVesselComponent>() : default;
        bool pours = tool.Get<ScoopingComponent>().Pours, moved = Cleaning.Use(stroke, kind, ref vessel, ref pours);
        tool.Get<ScoopingComponent>().Pours = pours;
        if (moved && holds) Set(tool, vessel);
        return moved;
    }

    /// <summary>Empties a tool into something else that holds fluids, or fills it from there when it is empty.</summary>
    public bool Exchange(Entity tool, Entity target)
    {
        if (tool == target || !tool.Has<FluidVesselComponent>() || !target.Has<FluidVesselComponent>()) return false;
        var (from, to) = (tool.Get<FluidVesselComponent>(), target.Get<FluidVesselComponent>());
        if (!Vessels.Exchange(ref from, ref to, Core.Substances)) return false;
        Set(tool, from);
        Set(target, to);
        return true;
    }

    private void Set(Entity item, FluidVesselComponent vessel)
    {
        item.Set(vessel);
        DirtyReliable<FluidVesselComponent>(item);
    }

    public override void Update(float deltaTime)
    {
        float every = MathF.Max(_air.Settings.ReactionSeconds, 0.01f);
        if ((_react += deltaTime) < every) return;
        float seconds = MathF.Min(_react, 2f);
        _react = 0f;
        if (!Runs) return;
        _scratch.Clear();
        // One kind alone reacts with nothing.
        Core.World.Query(in Filled, (Entity e, ref FluidVesselComponent vessel) => { if (vessel.Litres is { Count: > 1 }) _scratch.Add(e); });
        foreach (var item in _scratch)
        {
            var vessel = item.Get<FluidVesselComponent>();
            var mix = Vessels.Mix(vessel, Core.Substances);
            var zone = item.Has<TransformComponent>() ? _air.ZoneAt(item.Get<TransformComponent>().Position.ToFloat()) : null;
            bool any = false;
            Reactor.Step(new ReactiveVessel(mix, zone, Core.Substances, _air.Settings.StandardPressure), new ReactionState(), Core.Reactions,
                _air.Settings.StandardPressure, seconds, (_, _) => any = true);
            if (!any) continue;
            vessel.Litres = new Dictionary<string, double>();
            Vessels.Put(ref vessel, mix, Core.Substances);
            Set(item, vessel);
        }
    }
}
