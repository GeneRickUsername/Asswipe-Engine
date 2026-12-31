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
    /// <summary>How much of a real wormhole's bending of light there is around a mouth. 0 is none: then a mouth is only a ball with another world in it.</summary>
    public float Bend = 1f;
    /// <summary>How quickly that falls off away from the mouth. Light that passes at some number of radii is bent by about 1 / number ^ this.</summary>
    public float LensFall = 1.4f;
    /// <summary>From this many radii on light isn't bent any more. It lets off from half of that.</summary>
    public float LensRadii = 8f;
    /// <summary>What stands this many radii behind the middle of a mouth, or further, is bent in full. Closer than that it is bent less, so
    /// that the ground a mouth stands in stays in one piece.</summary>
    public float LensBehind = 3f;
    /// <summary>Up to this many radii from a mouth the sun and the lamps on its other side shine straight through it. It lets off from half of
    /// that. 0 is none.</summary>
    public float LightRadii = 8f;
    /// <summary>Light from all sides on the other side until its bounced light is known, and how much of its sky is added to that.</summary>
    public Vector3 Ambient = new(0.05f);
    public float SkyShare = 0.25f;
    /// <summary>The sky over ground with air, straight up, at the horizon and below it, as parts of the sunlight.</summary>
    public Vector3 SkyUp = new(0.06f, 0.13f, 0.32f), SkyLevel = new(0.28f, 0.34f, 0.42f), SkyDown = new(0.1f, 0.1f, 0.1f);
    /// <summary>After this many times around the throat (radians) light starts to fade.</summary>
    public float FadeAfter = 9f;
    /// <summary>Light from all sides on whoever is in a throat, seen from outside, and how high its lamps hang (m).</summary>
    public Vector3 ThroatAmbient = new(0.3f, 0.32f, 0.36f);
    public float ThroatLightHeight = 3f;
    /// <summary>How hard a throat pulls toward its floor (g), and how high over it that reaches (m).</summary>
    public float ThroatPull = 1f;
    public float ThroatPullHeight = 30f;
    /// <summary>How far from a mouth (m) the camera starts to come closer to the player, and how far from them it is when it is close, as it
    /// stays all the way through the throat.</summary>
    public float CameraNear = 4.5f, CameraClose = 1f;
    /// <summary>How far off a mouth the camera stays, and how high above the player's feet (m) it is pulled in to.</summary>
    public float CameraGap = 0.15f, CameraHeight = 1.7f;
}
