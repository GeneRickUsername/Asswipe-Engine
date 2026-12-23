using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Prototypes.Wormholes;

/// <summary>How wormholes behave (<c>- type: wormholeRules</c>).</summary>
public sealed class WormholeRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlDotNet.Serialization.YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>No mouth is smaller than this (m): a body wouldn't fit.</summary>
    public float Smallest = 2f;
    /// <summary>How long (s) a machine waits before it tries again when something is in the way.</summary>
    public float Retry = 1f;
    /// <summary>How high above the middle (m) the room around a mouth is looked at, and in how many directions.</summary>
    public float LookHeight = 1f;
    public int LookDirections = 16;
    /// <summary>How far past a wormhole people and items are still sent to a player who stands right at it (m).</summary>
    public float PeopleReach = 2000f, ItemReach = 300f;
    /// <summary>How many mouths one shot can go through.</summary>
    public int ShotCrossings = 4;
    /// <summary>How far off a mouth the camera stays, and how high above the player's feet (m) it is pulled in to.</summary>
    public float CameraGap = 0.15f, CameraHeight = 1.7f;
}
