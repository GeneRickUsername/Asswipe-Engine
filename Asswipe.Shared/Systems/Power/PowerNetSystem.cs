using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Power;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Systems.Power;

/// <summary>
/// PipeNet-style electrical grid solver (<see cref="PowerSourceComponent"/> + <see cref="BatterySlotComponent"/> +
/// <see cref="MechanicalCrankComponent"/>). Aggregates supply &amp; demand per space/net, discharges or recharges
/// battery banks, feeds <see cref="PowerCableComponent.Gives"/>, and drives mechanical crank torque with zero electrical
/// power required. Runs at PrePhysics / 9 (right before <see cref="MachineBoardSystem"/> at 10).
/// </summary>
public sealed class PowerNetSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 8; // after ShipPowerSystem (7), before DataWireSystem (9) and MachineBoardSystem (10)

    private static readonly QueryDescription Sources = new QueryDescription().WithAll<PowerSourceComponent>();
    private static readonly QueryDescription Cables = new QueryDescription().WithAll<PowerCableComponent, MachineIndicatorComponent>();
    private static readonly QueryDescription Batteries = new QueryDescription().WithAll<BatterySlotComponent, MachineIndicatorComponent>();
    private static readonly QueryDescription Cranks = new QueryDescription().WithAll<MechanicalCrankComponent, MachineControlComponent>();

    private readonly Dictionary<(int Slot, string Net), float> _supply = new();
    private readonly Dictionary<(int Slot, string Net), float> _genTotal = new();
    private readonly Dictionary<(int Slot, string Net), float> _demand = new();
    private readonly Dictionary<(int Slot, string Net), float> _share = new();
    private readonly List<(Entity Ent, (int Slot, string Net) Key)> _sourceList = new();
    private readonly List<(Entity Ent, (int Slot, string Net) Key)> _cableList = new();

    public override void Update(float deltaTime)
    {
        float dt = Math.Clamp(deltaTime, 0f, 0.1f);
        float hours = dt / 3600f;

        _supply.Clear();
        _genTotal.Clear();
        _demand.Clear();
        _share.Clear();
        _sourceList.Clear();
        _cableList.Clear();

        // 1. Gather all generators & battery banks per (spaceSlot, netId)
        Core.World.Query(in Sources, (Entity e, ref PowerSourceComponent src) =>
        {
            if (!src.Enabled) return;
            var key = (_spaces.SlotOf(e), src.NetId ?? string.Empty);
            float gen = MathF.Max(0f, src.OutputKw);
            float avail = gen;
            if (src.StoredKwh > 1e-5f && src.MaxDischargeKw > 0f)
                avail += src.MaxDischargeKw;
            _genTotal[key] = _genTotal.GetValueOrDefault(key) + gen;
            _supply[key] = _supply.GetValueOrDefault(key) + avail;
            _sourceList.Add((e, key));
        });

        // 2. Gather all PowerCable loads per (spaceSlot, netId)
        Core.World.Query(in Cables, (Entity e, ref PowerCableComponent cable, ref MachineIndicatorComponent ind) =>
        {
            if (ind.Machine == Entity.Null || !ind.Machine.IsAlive()) return;
            var key = (_spaces.SlotOf(ind.Machine), string.Empty);
            _demand[key] = _demand.GetValueOrDefault(key) + MathF.Max(0f, cable.Kilowatts);
            _cableList.Add((e, key));
        });

        // 3. Compute net share (0..1) and update battery storage
        foreach (var (key, sup) in _supply)
        {
            float dem = _demand.GetValueOrDefault(key);
            _share[key] = dem <= 1e-5f ? 1f : Math.Clamp(sup / dem, 0f, 1f);
        }

        for (int i = 0; i < _sourceList.Count; i++)
        {
            var (ent, key) = _sourceList[i];
            ref var src = ref ent.Get<PowerSourceComponent>();
            float dem = _demand.GetValueOrDefault(key);
            float netGen = _genTotal.GetValueOrDefault(key);
            if (dem > netGen && src.StoredKwh > 0f)
            {
                float draw = MathF.Min(dem - netGen, src.MaxDischargeKw);
                src.StoredKwh = MathF.Max(0f, src.StoredKwh - draw * hours);
            }
            else if (netGen > dem && src.StoredKwh < src.MaxStoredKwh)
            {
                float charge = MathF.Min(netGen - dem, src.MaxChargeKw);
                src.StoredKwh = MathF.Min(src.MaxStoredKwh, src.StoredKwh + charge * hours);
            }
        }

        // 4. Feed PowerCableComponent.Gives (takes the max of ShipPowerSystem thermal power and PowerNet grid power)
        for (int i = 0; i < _cableList.Count; i++)
        {
            var (ent, key) = _cableList[i];
            if (_share.TryGetValue(key, out float s))
            {
                ref var cable = ref ent.Get<PowerCableComponent>();
                cable.Gives = MathF.Max(cable.Gives, cable.Level * s);
            }
        }

        // 5. Local BatterySlot doodads power their machine's hooks directly (works even with grid offline)
        Core.World.Query(in Batteries, (Entity e, ref BatterySlotComponent bat, ref MachineIndicatorComponent ind) =>
        {
            if (ind.Machine == Entity.Null || !ind.Machine.IsAlive()) return;
            float level = 0f;
            if (bat.HasBattery && bat.StoredKwh > 1e-5f)
            {
                level = bat.Level;
                bat.StoredKwh = MathF.Max(0f, bat.StoredKwh - bat.OutputKw * 0.1f * hours);
            }
            if (ind.Machine.Has<MachineHooksComponent>() && !string.IsNullOrEmpty(ind.Net))
            {
                var gives = ind.Machine.Get<MachineHooksComponent>().Gives;
                gives[ind.Net] = MathF.Max(gives.GetValueOrDefault(ind.Net), level);
            }
        });

        // 6. Mechanical HandCranks output torque directly onto their machine's hooks — zero electrical power needed
        Core.World.Query(in Cranks, (Entity e, ref MechanicalCrankComponent crank, ref MachineControlComponent ctrl) =>
        {
            if (ctrl.Machine == Entity.Null || !ctrl.Machine.IsAlive()) return;
            float speed = MathF.Abs(ctrl.Velocity);
            float outVal = MathF.Min(crank.MaxOutput, speed * crank.TorqueGain);
            crank.Output = outVal;
            if (ctrl.Machine.Has<MachineHooksComponent>() && !string.IsNullOrEmpty(crank.Net))
                ctrl.Machine.Get<MachineHooksComponent>().Gives[crank.Net] = outVal;
        });
    }
}
