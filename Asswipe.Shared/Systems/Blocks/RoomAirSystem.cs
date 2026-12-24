using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Events.Blocks;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Blocks;

namespace Asswipe.Shared.Systems.Blocks;

/// <summary>Maps the air of every grid with a <see cref="BlockAirComponent"/>, keeps it right as blocks change, and lets it flow.</summary>
public sealed class RoomAirSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -144;

    private static readonly QueryDescription Unmapped = new QueryDescription().WithAll<BlockGridComponent, BlockAirComponent>().WithNone<AirMapComponent>();
    private static readonly QueryDescription Mapped = new QueryDescription().WithAll<BlockAirComponent, AirMapComponent>();
    private static readonly QueryDescription Placed = new QueryDescription().WithAll<AirMapComponent, TransformComponent>();

    private readonly List<Entity> _scratch = new();
    private RoomAirPrototype? _settings;

    public RoomAirPrototype Settings => _settings ??= Proto.TryIndex<RoomAirPrototype>(RoomAirPrototype.DefaultId) ?? new RoomAirPrototype();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Unmapped, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            float pressure = e.Get<BlockAirComponent>().StartPressure;
            AddComponent(e, new AirMapComponent { Map = new AirMap(e.Get<BlockGridComponent>().Grid, Core.Blocks, volume => Fill(volume, pressure)) });
        }

        float step = MathF.Max(Settings.StepSeconds, 0.01f);
        Core.World.Query(in Mapped, (ref BlockAirComponent air, ref AirMapComponent zones) =>
        {
            for (zones.Waiting += deltaTime; zones.Waiting >= step; zones.Waiting -= step)
            {
                AirFlow.Step(zones.Map, Settings, Outside(air), step, zones.Backwards);
                zones.Backwards = !zones.Backwards;
            }
        });
    }

    [Event]
    public void OnBlockChanged(Entity<AirMapComponent> ent, ref BlockChangedEvent ev)
    {
        var air = ent.Owner.Get<BlockAirComponent>();
        ent.Comp.Map.Changed(ev.Cell, ev.Before, volume => Outside(air, volume));
    }

    /// <summary>The air at a world point, or null outside.</summary>
    public AirZone? ZoneAt(Vector3D<double> point) => At(point, (map, cell) => map.ZoneAt(cell));

    /// <summary>The room a world point is in, or null outside.</summary>
    public Room? RoomAt(Vector3D<double> point) => At(point, (map, cell) => map.RoomAt(cell));

    /// <summary>The grid with a room around a world point.</summary>
    public Entity? GridAt(Vector3D<double> point)
    {
        Entity? found = null;
        Core.World.Query(in Placed, (Entity e, ref AirMapComponent zones, ref TransformComponent t) =>
        {
            if (found == null && zones.Map.RoomAt(BlockCell.At(BlockGridSystem.ToGrid(t, point))) != null) found = e;
        });
        return found;
    }

    /// <summary>What 1 m^3 outside a grid holds.</summary>
    public GasMix Outside(in BlockAirComponent air) => Outside(air, 1.0);

    private GasMix Outside(in BlockAirComponent air, double volume) => Fill(volume, air.OutsidePressure, air.OutsideGases, air.OutsideTemperature);

    /// <summary>What is outside a grid.</summary>
    public Surroundings Around(in BlockAirComponent air) => new(Outside(air), air.SpaceTemperature);

    /// <summary>What a zone's air is like.</summary>
    public Air AirIn(AirZone zone) =>
        Air.Of((float)zone.Pressure(Settings.StandardPressure), (float)zone.Gas.Temperature, zone.Gas.Litres.ToDictionary(g => g.Key, g => (float)g.Value));

    private T? At<T>(Vector3D<double> point, Func<AirMap, BlockCell, T?> read) where T : class
    {
        T? found = null;
        Core.World.Query(in Placed, (ref AirMapComponent zones, ref TransformComponent t) =>
            found ??= read(zones.Map, BlockCell.At(BlockGridSystem.ToGrid(t, point))));
        return found;
    }

    private GasMix Fill(double volume, float pressure, IReadOnlyDictionary<string, float>? gases = null, float? temperature = null) =>
        GasMix.Filling(Core.Substances, volume, gases ?? Settings.Breathable, pressure, Settings.StandardPressure, temperature ?? Settings.Temperature);
}
