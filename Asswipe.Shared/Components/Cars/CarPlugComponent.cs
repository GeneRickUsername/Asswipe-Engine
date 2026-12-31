using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Cars;

/// <summary>
/// Beside a <see cref="Asswipe.Shared.Components.Machines.MachineIndicatorComponent"/> (<c>- type: CarPlug</c>): joins the board of its
/// machine to the car the machine stands on. It has a hook for each net.
/// </summary>
[NotReplicated]
public struct CarPlugComponent : IComponent
{
    public string Steer = "steer", Gas = "gas", Brake = "brake", Start = "start", Reverse = "reverse", Fuel = "fuel", Revs = "revs", Speed = "speed";
    /// <summary>The levels of <see cref="Fuel"/>, <see cref="Revs"/> and <see cref="Speed"/> that are a full tank, the most revs, and how fast (m/s) the last one is.</summary>
    public float Full = 3f, MostSpeed = 40f;

    /// <summary>What a fitted plug's hooks have behind their names. Null while it is loose.</summary>
    [YamlIgnore] public string? Hook { get; set; } = string.Empty;
    /// <summary>What it tells the board now.</summary>
    [YamlIgnore] public float FuelLevel, RevsLevel, SpeedLevel;

    public CarPlugComponent() { }

    /// <summary>What it listens to.</summary>
    [YamlIgnore] public readonly string[] Takes => [Steer, Gas, Brake, Start, Reverse];
    [YamlIgnore] public readonly (string Net, float Level)[] Gives => [(Fuel, FuelLevel), (Revs, RevsLevel), (Speed, SpeedLevel)];

    /// <summary>The hook one of its nets is on, or nothing.</summary>
    public readonly string On(string net) => Hook == null || net.Length == 0 ? string.Empty : net + Hook;
}
