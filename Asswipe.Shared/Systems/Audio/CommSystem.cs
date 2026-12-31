using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Audio;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Audio;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Audio;

/// <summary>Knows every comm unit that is on, and works out who hears whom through them. Runs where the rooms' air is known, since a
/// unit without air round it hears nobody but its wearer.</summary>
public sealed class CommSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private WormholeSystem _wormholes = default!;
    [Dependency] private AirSystem _air = default!;

    private static readonly QueryDescription Fitted = new QueryDescription().WithAll<CommUnitComponent, MachineIndicatorComponent>();
    private static readonly QueryDescription Units = new QueryDescription().WithAll<CommUnitComponent>();
    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    private readonly List<CommUnit> _saying = [];
    private CommRulesPrototype? _rules;
    private float _wait;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 12; // after the boards

    public CommRulesPrototype Rules => _rules ??= Proto.TryIndex<CommRulesPrototype>(CommRulesPrototype.DefaultId) ?? new CommRulesPrototype();
    public CommNet Net { get; } = new();

    public override void Update(float deltaTime)
    {
        if ((_wait -= deltaTime) > 0f) return;
        _wait = Rules.Often;
        Look();
    }

    /// <summary>Finds the units that are on.</summary>
    public void Look()
    {
        Net.Clear();
        if (Core.World.CountEntities(in Units) == 0) return;
        foreach (var hole in _wormholes.Open) Net.Join(StarAt(hole.Near.Center), StarAt(hole.Far.Center));
        Core.World.Query(in Fitted, (Entity e, ref CommUnitComponent unit) =>
        {
            float level = PartPower.Of(e, out var machine);
            if (machine != Entity.Null && machine.Has<TransformComponent>()) Add(machine, unit, (int)MathF.Round(level), worn: false);
        });
        Core.World.Query(in Bodies, (Entity body) =>
        {
            if (Worn(body) is var item && item != Entity.Null) Add(body, item.Get<CommUnitComponent>(), item.Get<CommUnitComponent>().Channel, worn: true);
        });
    }

    /// <summary>The unit someone wears. Null without one.</summary>
    public Entity Worn(Entity body) => WornGear.On(Core.World, body).FirstOrDefault(item => item.Has<CommUnitComponent>(), Entity.Null);

    /// <summary>Puts the unit someone wears on a channel. 0 turns it off.</summary>
    public bool Tune(Entity body, int channel)
    {
        var item = Worn(body);
        if (channel < 0 || channel > Rules.Channels || item == Entity.Null) return false;
        item.Get<CommUnitComponent>().Channel = channel;
        DirtyReliable<CommUnitComponent>(item);
        _wait = 0f;
        return true;
    }

    /// <summary>The units that say again what someone says.</summary>
    public IReadOnlyList<CommUnit> Answering(Entity speaker, in Vector3D<double> from)
    {
        if (Net.Units.Count == 0) return [];
        var at = from;
        Net.Answering(speaker, unit => Apart(at, unit, Net.Hears), _saying);
        return _saying;
    }

    /// <summary>How far away a voice seems (m). Infinitely far when there is no air to carry it, unless the two touch.</summary>
    /// <param name="within">Further off than this (m) counts as infinitely far as well.</param>
    public double Apart(in Vector3D<double> from, in Vector3D<double> to, double within)
    {
        double apart = Wormhole.Apparent(_wormholes.Open, from, to, out _);
        if (apart > within) return double.PositiveInfinity;
        return apart <= Rules.Touch || Rules.Share(_air.AirAt(from).Pressure, _air.AirAt(to).Pressure) > Rules.Silent ? apart : double.PositiveInfinity;
    }

    private void Add(Entity holder, in CommUnitComponent unit, int channel, bool worn)
    {
        var at = holder.Get<TransformComponent>().Position + MiddleOf(holder);
        Net.Add(new CommUnit(holder, worn, at, Math.Min(channel, Rules.Channels), unit.Hears, unit.Carries, StarAt(at)));
    }

    /// <summary>From where something stands to its middle, or to the panel of a machine.</summary>
    private Vector3D<double> MiddleOf(Entity e) => (System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitY, e.Get<TransformComponent>().Rotation) * Rules.BodyMiddle).ToDouble();

    private string StarAt(in Vector3D<double> at) =>
        _spaces.EntityOf(_spaces.SlotAt(at)) is var space && space != Entity.Null && space.Has<SkyPlaceComponent>() ? space.Get<SkyPlaceComponent>().System : string.Empty;
}
