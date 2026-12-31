using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Ocean;

/// <summary>How loose things float (<c>- type: buoyancyRules</c>).</summary>
public sealed class BuoyancyRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>Of sea water (kg/m³). What is lighter for its size floats.</summary>
    public float Water = 1025f;
    /// <summary>Of people and creatures (kg/m³). Their colliders are only about as big as they are, so their size comes from their weight.</summary>
    public float Body = 960f;
    /// <summary>How much water holds back what goes through it (the drag coefficient), and the share of its speed that something slow loses each second.</summary>
    public float Drag = 1f, Damping = 1.5f;
    /// <summary>The share of the water it pushes aside that something has to take along.</summary>
    public float Dragged = 0.5f;
    /// <summary>However fast something goes in, water never brakes it harder than this (m/s²), so it goes deeper instead of stopping dead.</summary>
    public float MostBrake = 80f;
    /// <summary>The speed into the water (m/s) that doesn't hurt a body that lands flat, and one that goes in feet or head first.</summary>
    public float BearsFlat = 18f, BearsUpright = 32f;
    /// <summary>Farther from the camera than this (m) things float on a flat sea.</summary>
    public float WaveReach = 200f;

    /// <summary>Someone who stands: how high and wide they are, and how far apart their feet hold them against a push (m).</summary>
    public float StandHeight = 1.75f, StandWidth = 0.42f, Stance = 0.35f;
    /// <summary>The share of their weight that is always left to stand with, however deep they are.</summary>
    public float Footing = 0.35f;
    /// <summary>How much strength is left to someone a wave knocks over (0 is limp), and how long (s) they are safe from the next one once they are up.</summary>
    public float KnockedMuscle = 0.25f, KnockRest = 3f;
}
