using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Space;

/// <summary>How ships fly (<c>- type: shipRules</c>).</summary>
public sealed class ShipRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>The fastest a ship flies (m/s) and turns (degrees a second).</summary>
    public float MostSpeed = 300f, MostTurning = 30f;
    /// <summary>How fast it stops turning by itself (degrees a second, each second).</summary>
    public float Steady = 10f;
    /// <summary>The most the crew feels of the engines (g).</summary>
    public float MostFelt = 10f;
    /// <summary>The fastest anything falls aboard because of them (m/s).</summary>
    public float MostFall = 15f;
    /// <summary>How far (m) someone has to be out of the hull's box to be off the ship, so that nobody at its edge flickers.</summary>
    public float Leave = 0.5f;
    /// <summary>How far (m) from something solid a ship stops, and how many points along each edge of its hull look for it.</summary>
    public float Clearance = 0.3f;
    public int LookPoints = 4;
    /// <summary>How well a ship that lies on something keeps from sliding: the share of its weight that holds it.</summary>
    public float Grip = 0.6f;
    /// <summary>How long (s) nothing has to push a ship before one orbit says where it is from then on.</summary>
    public float Coast = 1f;
    /// <summary>How much of the pull on a ship may come from other bodies for one orbit to be good enough. With more it flies step by step, and all of them pull.</summary>
    public float Others = 0.05f;
    /// <summary>Seconds between two reports of a ship whose turning or push changes all the time.</summary>
    public float Report = 0.1f;
    /// <summary>The same for one that only drifts or spins.</summary>
    public float Remind = 5f;
}
