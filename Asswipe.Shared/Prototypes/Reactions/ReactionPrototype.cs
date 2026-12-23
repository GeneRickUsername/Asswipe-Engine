using Asswipe.Shared.EntityEffects;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Reactions;

/// <summary>
/// What substances that share a container turn into (<c>- type: reaction</c>): the same in a stomach, a room, a pipe or a
/// tank. Amounts are litres for one batch, gases at normal pressure, and heat is for that same batch.
/// </summary>
public sealed class ReactionPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Litres it uses up, by fluid id, or by a fluid's tag: any fluid with it will do.</summary>
    public Dictionary<string, float> Needs = new();
    /// <summary>Litres it makes, by fluid id. They should weigh as much as what it needs.</summary>
    public Dictionary<string, float> Makes = new();

    /// <summary>Share (0..1) of what can react that does each second.</summary>
    public float Rate = 0.1f;

    /// <summary>Degrees Celsius between which it happens.</summary>
    public float MinTemperature = float.NegativeInfinity;
    public float MaxTemperature = float.PositiveInfinity;
    /// <summary>kPa between which it happens.</summary>
    public float MinPressure;
    public float MaxPressure = float.PositiveInfinity;

    /// <summary>What sets it off below <see cref="MinTemperature"/> (Spark). Once it runs it keeps going until something is used up.</summary>
    public string StartsWith = string.Empty;

    /// <summary>Goes twice as fast for every this many degrees above <see cref="RateAt"/>, at most <see cref="MostSpeed"/> times. 0: heat makes no difference.</summary>
    public float DoublesEvery;
    public float RateAt = 20f;
    public float MostSpeed = 100f;
    /// <summary>How much faster gases react packed closer: speed follows pressure to this power. 0: no difference.</summary>
    public float PressurePower;

    /// <summary>kJ one batch gives off, or below 0 takes in.</summary>
    public float Heat;
    /// <summary>It never warms anything past this (degrees Celsius).</summary>
    public float HeatsTo = 2500f;

    /// <summary>
    /// What it does while it runs, scaled by the seconds: to the body it happens in, or in a room to everyone within
    /// <see cref="Radius"/> metres.
    /// </summary>
    public List<EntityEffect> Effects = new();
    public float Radius = 3f;
}
