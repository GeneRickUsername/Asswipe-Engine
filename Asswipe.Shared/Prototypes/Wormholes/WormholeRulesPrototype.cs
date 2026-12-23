using Asswipe.Shared.YAML;

using System.Numerics;

namespace Asswipe.Shared.Prototypes.Wormholes;

/// <summary>How wormholes behave (<c>- type: wormholeRules</c>).</summary>
public sealed class WormholeRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlDotNet.Serialization.YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>No mouth is smaller than this (m): a body wouldn't fit.</summary>
    public float Smallest = 1.5f;
    /// <summary>How long (s) a machine waits before it tries again when something is in the way.</summary>
    public float Retry = 1f;
    /// <summary>How high above the floor (m) the room around a mouth is looked at, and in how many directions.</summary>
    public float LookHeight = 1f;
    public int LookDirections = 16;
    /// <summary>How far past a wormhole people and items are still sent to a player who stands right at it (m).</summary>
    public float PeopleReach = 2000f, ItemReach = 300f;
    /// <summary>How many mouths one shot can go through.</summary>
    public int ShotCrossings = 4;
    /// <summary>A mouth is seen through from as far as this many times its radius.</summary>
    public float SeenRadii = 100f;
    /// <summary>How sharp the other side is: 1 is about as sharp as the rest of the picture.</summary>
    public float Detail = 0.75f;
    /// <summary>How high over the middle of the far mouth the other side is looked at from, as a share of the radius.</summary>
    public float CaptureHeight = 0.5f;
    /// <summary>How much more (degrees) the rim bends light than two spheres glued together do.</summary>
    public float Bend = 15f;
    /// <summary>Light from all sides on the other side, and how much of its sky is added to that.</summary>
    public Vector3 Ambient = new(0.05f);
    public float SkyShare = 0.25f;
    /// <summary>The sky over ground with air, straight up, at the horizon and below it, as parts of the sunlight.</summary>
    public Vector3 SkyUp = new(0.06f, 0.13f, 0.32f), SkyLevel = new(0.28f, 0.34f, 0.42f), SkyDown = new(0.1f, 0.1f, 0.1f);
    /// <summary>How far off a mouth the camera stays, and how high above the player's feet (m) it is pulled in to.</summary>
    public float CameraGap = 0.15f, CameraHeight = 1.7f;
}
