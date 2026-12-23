using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Spills;

/// <summary>How everything that is spilled moves and dries (<c>- type: spillRules</c>). How thick a fluid lies is on the fluid.</summary>
public sealed class SpillRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>Seconds between steps of flowing, and of drying.</summary>
    public float FlowSeconds = 0.1f, DrySeconds = 1f;
    /// <summary>Share (0..0.2) of the difference in height to each lower neighbor that flows there in one step.</summary>
    public float Spread = 0.2f;
    /// <summary>Litres of difference under which it has settled.</summary>
    public float Settled = 0.05f;
    /// <summary>What a wall and a ceiling hold of the film a floor would.</summary>
    public float WallHolds = 0.2f, CeilingHolds = 0.05f;
    /// <summary>Two patches in one cell are one when they face within this many degrees and lie within this many metres.</summary>
    public float MergeAngle = 30f, MergeDistance = 0.05f;
    /// <summary>A surface this level (the up part of its normal) is a floor, or a ceiling the other way round.</summary>
    public float FloorAt = 0.7f;
    /// <summary>Degrees. Powder slides to a neighbor where a heap is steeper than this.</summary>
    public float PowderSlope = 35f;
    /// <summary>Heaps are solid in steps this high (m), and grow under someone's feet this fast (m/s).</summary>
    public float PileStep = 0.1f, PileRise = 2f;
    /// <summary>Most cells it falls. Deeper than that it is gone.</summary>
    public int MostFall = 64;

    /// <summary>
    /// kg a second that a square metre dries, for each kg of vapor a litre of the air could still take, at normal pressure.
    /// Thinner air takes it up faster, as if it were never under <see cref="LeastPressure"/> kPa.
    /// </summary>
    public float DrySpeed = 400f, LeastPressure = 1f;
    /// <summary>How damp the air outside is already (0..1).</summary>
    public float OutdoorDamp = 0.5f;
    /// <summary>Seconds for a puddle to get two thirds of the way to the temperature of what it lies on.</summary>
    public float WarmSeconds = 20f;

    /// <summary>Seconds between messages about what changed, and the share of its volume a patch has to change by.</summary>
    public float TellSeconds = 0.25f, TellShare = 0.1f;
    /// <summary>With powder in it, a change of this many litres is always told.</summary>
    public float TellPowder = 10f;
    /// <summary>How far (m) from a body its blood can land.</summary>
    public float ReportReach = 12f;
    /// <summary>Litres a second that a body can make again, for how much a client may say it spilled.</summary>
    public float BodyRefill = 0.01f;
}
