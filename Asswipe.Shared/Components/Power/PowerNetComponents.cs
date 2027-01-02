using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Power;

/// <summary>
/// Standalone electrical power source (generator, solar panel, reactor, or battery bank) mounted inside a ship/station
/// space (<c>- type: PowerSource</c>). Feeds the space's <see cref="Asswipe.Shared.Systems.Power.PowerNetSystem"/>.
/// </summary>
[NotReplicated]
public struct PowerSourceComponent : IComponent
{
    /// <summary>Continuous generation output (kW). 0 for a pure battery bank.</summary>
    public float OutputKw = 15f;
    /// <summary>Stored energy (kWh) for battery banks or backup buffers.</summary>
    public float StoredKwh = 20f;
    public float MaxStoredKwh = 20f;
    /// <summary>Maximum discharge rate (kW) from stored energy when generation alone isn't enough.</summary>
    public float MaxDischargeKw = 25f;
    /// <summary>Maximum recharge rate (kW) when surplus generation is available.</summary>
    public float MaxChargeKw = 10f;
    public bool Enabled = true;
    /// <summary>Optional named electrical grid/bus tag (empty = space-wide default bus).</summary>
    public string NetId = string.Empty;

    public PowerSourceComponent() { }
}

/// <summary>
/// Local battery bay doodad mounted on a machine (<c>- type: BatterySlot</c>). Powers its machine's <c>power</c> net
/// (e.g. to drive a mechanical motor or emergency console) even when ship/station grid power is offline.
/// </summary>
[NotReplicated]
public struct BatterySlotComponent : IComponent
{
    public float StoredKwh = 2.0f;
    public float MaxStoredKwh = 2.0f;
    public float OutputKw = 4.0f;
    public float Level = 1.2f;
    public bool HasBattery = true;
    /// <summary>What the battery puts on its net now: <see cref="Level"/> while it holds charge, 0 once drained or taken out.</summary>
    [YamlIgnore] public float Gives;

    public BatterySlotComponent() { }
}

/// <summary>
/// Mechanical rotary crank or shaft input (<c>- type: MechanicalCrank</c>) placed beside a
/// <see cref="Asswipe.Shared.Components.Machines.MachineControlComponent"/>. Outputs mechanical newtons directly onto
/// its net whenever turned by a player — requires zero electrical power.
/// </summary>
[NotReplicated]
public struct MechanicalCrankComponent : IComponent
{
    public string Net = "crank";
    /// <summary>Newtons produced per rad/s of angular velocity.</summary>
    public float TorqueGain = 0.08f;
    /// <summary>Maximum mechanical output level.</summary>
    public float MaxOutput = 1.5f;
    [YamlIgnore] public float Output;

    public MechanicalCrankComponent() { }
}
