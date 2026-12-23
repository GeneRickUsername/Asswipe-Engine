using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Blocks;

/// <summary>How air moves inside ships and stations (<c>- type: roomAir</c>). The game uses the one called <see cref="DefaultId"/>.</summary>
public sealed class RoomAirPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Share of the real flow through a hole. Real air empties a hall in a few seconds, too fast to react to.</summary>
    public float FlowScale = 0.1f;

    /// <summary>Real speed (m/s) at which air leaves through a hole into vacuum: m^3 a second for each m^2.</summary>
    public float VacuumSpeed = 200f;

    /// <summary>Heat capacity ratio of the gas: how the flow slows as the two pressures get closer.</summary>
    public float HeatRatio = 1.4f;

    /// <summary>Speed (m/s) at which gases mix through an opening without any pressure difference.</summary>
    public float MixSpeed = 0.5f;

    /// <summary>Seconds between flow steps.</summary>
    public float StepSeconds = 0.1f;

    /// <summary>Most of the way to equal that one step moves two neighbours, so many neighbours can't overshoot.</summary>
    public float MaxStepShare = 1f / 6f;

    /// <summary>Neighbours this close (share of the standard pressure, every gas) are equal and left alone.</summary>
    public float Equal = 0.0001f;

    /// <summary>The pressure (kPa) at which a gas fills as many litres as are counted.</summary>
    public float StandardPressure = 101.325f;

    /// <summary>A zone with a hole whose air is this close to outside's (share of the standard pressure, every gas) is outside.</summary>
    public float SameAsOutside = 0.005f;

    /// <summary>Degrees Celsius that rooms start with, and of the air outside where there is any.</summary>
    public float Temperature = 15f;

    /// <summary>Seconds between steps of heat passing, which is slow.</summary>
    public float HeatSeconds = 1f;

    /// <summary>Seconds between steps of reactions in rooms and pipes.</summary>
    public float ReactionSeconds = 0.5f;

    /// <summary>W that pass between 1 m^2 and air at normal pressure for each degree between them. Thin air takes less.</summary>
    public float AirHeat = 10f;

    /// <summary>Share (0..1) of a perfect radiator's heat that pipes and blocks give off in vacuum.</summary>
    public float Emissivity = 0.9f;

    /// <summary>Two things this close (degrees) are equally warm and pass no heat.</summary>
    public float EquallyWarm = 0.01f;

    /// <summary>How many times faster than real people use up a room's air. Real breathing takes days to spoil a room.</summary>
    public float BreathScale = 10f;

    /// <summary>The server tells a client about the air its character breathes when any gas has changed this much (kPa).</summary>
    public float TellStep = 0.2f;

    /// <summary>The air sealed rooms start with: gas id to share.</summary>
    public Dictionary<string, float> Breathable = new() { ["Nitrogen"] = 0.79f, ["Oxygen"] = 0.21f };
}
