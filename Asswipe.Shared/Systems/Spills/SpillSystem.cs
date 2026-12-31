using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Reactions;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Spills;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Spills;

/// <summary>
/// Liquid puddles and powder piles spilled onto the open world, planet terrain, brushes, and craft hulls.
/// </summary>
public sealed class SpillSystem : EntitySystem
{
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private SpaceSystem _spaces = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -139;

    private const float Off = 0.05f;
    private const double StandardPressure = 101.325;

    private static readonly QueryDescription Spilled = new QueryDescription().WithAll<SpillMapComponent>();

    private readonly List<(Entity Grid, ReactionEvent Event)> _ran = new();
    private SpillRulesPrototype? _rules;
    private float _flow, _dry, _react;

    public SpillRulesPrototype Rules => _rules ??= Proto.TryIndex<SpillRulesPrototype>(SpillRulesPrototype.DefaultId) ?? new SpillRulesPrototype();

    /// <summary>What is spilled in the open world; null while nothing is.</summary>
    public SpillMap? Open { get; private set; }

    public IEnumerable<(Entity Grid, SpillMap Map)> All()
    {
        var all = new List<(Entity, SpillMap)>();
        if (Open != null) all.Add((Entity.Null, Open));
        Core.World.Query(in Spilled, (Entity e, ref SpillMapComponent c) => all.Add((e, c.Map)));
        return all;
    }

    public bool SupportsPuddles(in Vector3D<double> point) => _ships.SupportsPuddles(point);

    public SpillPatch? Pour(Vector3D<double> point, Vector3 normal, string fluid, double litres)
    {
        if (!(litres > 0.0) || !double.IsFinite(litres) || Proto.TryIndex<FluidPrototype>(fluid) is not { State: not SubstanceState.Gas }) return null;
        if (!SupportsPuddles(point) && Core.Substances.StateOf(fluid) == SubstanceState.Liquid) return null;
        var mix = new GasMix(Core.Substances);
        mix.Add(fluid, litres);
        return Place(point, normal) is { } to ? to.Map.Add(to.Cell, to.At, to.Normal, mix) : null;
    }

    public SpillPlace? Place(Vector3D<double> point, Vector3 normal)
    {
        normal = normal.LengthSquared() > 1e-6f ? Vector3.Normalize(normal) : Vector3.UnitY;

        foreach (var (grid, map) in All())
        {
            var under = point - (normal * Off).ToDouble();
            Vector3 inside = grid != Entity.Null && grid.Has<TransformComponent>()
                ? ToLocal(grid.Get<TransformComponent>(), under)
                : under.ToFloat();
            if (map.Heap(inside) is { } heap) return new SpillPlace(map, heap.Cell, new Vector3(inside.X - heap.Cell.X, heap.At.Y, inside.Z - heap.Cell.Z), Vector3.UnitY);
        }

        var into = SpillCell.At(point + (normal * Off).ToDouble());
        Open ??= new SpillMap(new WorldGround(() => Core.WorldQuery, OpenPressure()), Core.Substances, Rules, Fluid);
        return new SpillPlace(Open, into, (point - into.ExactCorner).ToFloat(), normal);
    }

    private FluidPrototype? Fluid(string id) => Proto.TryIndex<FluidPrototype>(id);
    private double OpenPressure() => _spaces.InfoAt(default).AirPressure;

    [Event] public void OnMapUnloaded(ref MapUnloadedEvent ev) => Open = null;
    [Event] public void OnMapLoaded(ref MapLoadedEvent ev) => Open = null;

    public void Clear()
    {
        Open = null;
        foreach (var (grid, _) in All().ToList())
            if (grid != Entity.Null) RemoveComponent<SpillMapComponent>(grid);
    }

    public SpillPatch? Over(Vector3D<double> point)
    {
        SpillPatch? found = Open?.Over(point.ToFloat());
        Core.World.Query(in Spilled, (Entity e, ref SpillMapComponent c) =>
        {
            if (found == null && e.Has<TransformComponent>()) found = c.Map.Over(ToLocal(e.Get<TransformComponent>(), point));
        });
        return found;
    }

    public bool Messy(Vector3D<double> point)
    {
        static bool Dirty(SpillPatch? patch) => patch != null && patch.Holds.Litres.Any(l => l.Key != FluidContainersComponent.Water && l.Value > SpillMap.Least);
        point += Vector3D<double>.UnitY * Off;
        bool found = Dirty(Open?.Lying(SpillCell.At(point)));
        Core.World.Query(in Spilled, (Entity e, ref SpillMapComponent c) =>
        {
            if (!found && e.Has<TransformComponent>()) found = Dirty(c.Map.Lying(SpillCell.At(ToLocal(e.Get<TransformComponent>(), point))));
        });
        return found;
    }

    public override void Update(float deltaTime)
    {
        var all = All().ToList();
        for (_flow = MathF.Min(_flow + deltaTime, 1f); _flow >= Rules.FlowSeconds; _flow -= MathF.Max(Rules.FlowSeconds, 0.01f))
            foreach (var (_, map) in all) map.Step();

        float reacts = 0.25f, dries = MathF.Max(Rules.DrySeconds, 0.05f);
        for (_react = MathF.Min(_react + deltaTime, 2f); _react >= reacts; _react -= reacts)
            foreach (var (grid, map) in all) React(grid, map, reacts);
        for (_dry = MathF.Min(_dry + deltaTime, 4f); _dry >= dries; _dry -= dries)
            foreach (var (_, map) in all) Drying.Step(map, Core.Substances, Fluid, StandardPressure, dries);
    }

    private void React(Entity grid, SpillMap map, float seconds)
    {
        _ran.Clear();
        foreach (var patch in map.Patches.ToList())
        {
            var mix = new ReactivePatch(patch, map.Ground.OutsidePressure, Core.Substances);
            bool any = false;
            Reactor.Step(mix, patch.Reacting, Core.Reactions, StandardPressure, seconds, (reaction, _) =>
            {
                any = true;
                _ran.Add((grid, new ReactionEvent(patch.Cell, reaction.Kind.ID, seconds, (float)mix.Temperature, (float)mix.Pressure)));
            });
            if (any) map.Touch(patch);
        }
        foreach (var (on, ev) in _ran)
        {
            var raised = ev;
            if (on != Entity.Null) EventBus.Raise(on, ref raised);
        }
    }

    private static Vector3 ToLocal(in TransformComponent t, in Vector3D<double> world) =>
        Vector3.Transform((world - t.Position).ToFloat(), Quaternion.Inverse(t.Rotation));
}
