using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Cars;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Spills;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// Tracks fuel tanks (<see cref="CarTankComponent"/>) attached to continuous craft roots and supplies fuel to vehicle engines.
/// </summary>
public sealed class CarTankSystem : EntitySystem
{
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private SpillSystem _spills = default!;

    private static readonly QueryDescription Tanks = new QueryDescription().WithAll<CarTankComponent, FluidVesselComponent, TransformComponent>();
    private static readonly QueryDescription FuelledCrafts = new QueryDescription().WithAll<FuelledComponent, TransformComponent>().WithAny<HullCageComponent, FrameGraphComponent>();

    private const float Every = 0.5f, Told = 0.05f;

    private readonly List<Entity> _scratch = [];
    private readonly Dictionary<Entity, double> _told = new();
    private CarRulesPrototype? _rules;
    private float _waited = Every;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -143;

    public CarRulesPrototype Rules => _rules ??= Proto.TryIndex<CarRulesPrototype>(CarRulesPrototype.DefaultId) ?? new CarRulesPrototype();

    public override void Update(float deltaTime)
    {
        if ((_waited += deltaTime) < Every) return;
        _waited = 0f;
        _scratch.Clear();
        Core.World.Query(in Tanks, (Entity e) => { if (Decides(e)) _scratch.Add(e); });
        foreach (var e in _scratch) if (!SkeletonHierarchy.IsAlive(e.Get<CarTankComponent>().Grid)) Empty(e);
        foreach (var gone in _told.Keys.Where(e => !e.IsAlive()).ToList()) _told.Remove(gone);

        _scratch.Clear();
        Core.World.Query(in FuelledCrafts, (Entity e) => { if (Decides(e)) _scratch.Add(e); });
        foreach (var craft in _scratch) Fill(craft);
    }

    private bool Decides(Entity e) => Core.IsServer || !e.Has<ReplicatedTag>();

    private void Fill(Entity craft)
    {
        var stands = craft.Get<TransformComponent>();
        double comes = craft.Has<FuelledComponent>() ? craft.Get<FuelledComponent>().Litres : 0.0;
        if (comes > 0.0 && Proto.HasEntityPrototype(Rules.Tank))
        {
            var made = Proto.SpawnFromPrototype(Rules.Tank);
            if (SkeletonHierarchy.IsAlive(made) && made.Has<CarTankComponent>())
            {
                made.Get<CarTankComponent>() = new CarTankComponent { Grid = craft };
                ref var t = ref made.Get<TransformComponent>();
                (t.Position, t.Rotation) = (stands.Position, stands.Rotation);
                t.WorldMatrix = t.LocalMatrix;
                if (made.Has<FluidVesselComponent>())
                {
                    ref var vessel = ref made.Get<FluidVesselComponent>();
                    vessel.Litres = new Dictionary<string, double>(StringComparer.Ordinal) { [Rules.Fuel] = Math.Min(comes, vessel.Capacity) };
                }
                _maps.Adopt(made, with: craft);
                _maps.EntitySpawned?.Invoke(made);
            }
        }
        if (craft.Has<FuelledComponent>()) RemoveComponent<FuelledComponent>(craft);
    }

    private void Empty(Entity tank)
    {
        var (at, down) = (tank.Get<TransformComponent>().Position, Vector3.Transform(-Vector3.UnitY, tank.Get<TransformComponent>().Rotation));
        if (_spills.SupportsPuddles(at) && tank.Get<FluidVesselComponent>().Litres is { Count: > 0 } contents)
        {
            var world = Core.WorldQuery is Asswipe.Shared.Physics.ShipWorldQuery ships ? ships.Inner : Core.WorldQuery;
            if (world != null && world.RaycastWorld(at, down, 3f, out var floor))
                foreach (var (fluid, litres) in contents)
                    _spills.Pour(at + (down * floor.Distance).ToDouble(), floor.Normal, fluid, litres);
        }
        DespawnEntity(tank);
    }

    public List<Entity> Of(Entity craft)
    {
        var found = new List<Entity>();
        Core.World.Query(in Tanks, (Entity e, ref CarTankComponent tank) => { if (tank.Grid == craft) found.Add(e); });
        return found;
    }

    public void Gather(Dictionary<Entity, List<Entity>> into)
    {
        foreach (var list in into.Values) list.Clear();
        Core.World.Query(in Tanks, (Entity e, ref CarTankComponent tank) =>
        {
            if (into.TryGetValue(tank.Grid, out var list)) list.Add(e);
        });
    }

    public (double Litres, double Room) FuelIn(Entity craft) => FuelIn(Of(craft));

    public (double Litres, double Room) FuelIn(List<Entity> tanks)
    {
        double litres = 0.0, room = 0.0;
        foreach (var e in tanks)
        {
            var v = e.Get<FluidVesselComponent>();
            litres += v.Litres?.GetValueOrDefault(Rules.Fuel) ?? 0.0;
            room += v.Capacity;
        }
        return (litres, room);
    }

    public bool Burn(Entity craft, double litres) => Burn(Of(craft), litres);

    public bool Burn(List<Entity> tanks, double litres)
    {
        if (litres <= 0.0) return true;
        foreach (var e in tanks)
        {
            ref var v = ref e.Get<FluidVesselComponent>();
            if (v.Litres == null || !v.Litres.TryGetValue(Rules.Fuel, out double has) || has <= 0.0) continue;
            double take = Math.Min(has, litres);
            if (has - take <= 1e-6) v.Litres.Remove(Rules.Fuel); else v.Litres[Rules.Fuel] = has - take;
            litres -= take;
            if (!_told.TryGetValue(e, out double was) || Math.Abs(was - (has - take)) >= Told)
            {
                _told[e] = has - take;
                DirtyReliable<FluidVesselComponent>(e);
            }
            if (litres <= 1e-6) return true;
        }
        return false;
    }
}
