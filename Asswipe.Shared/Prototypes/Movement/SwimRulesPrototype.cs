using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Movement;

/// <summary>How bodies move in deep water (<c>- type: swimRules</c>).</summary>
public sealed class SwimRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>Water deeper than <see cref="Start"/> over the feet (m) is swum in, until there is ground to stand on with less than <see cref="Stop"/> over it.</summary>
    public float Start = 1.4f, Stop = 1.2f;
    /// <summary>With less water than this over the feet (m) a body falls back into it.</summary>
    public float Leave = 0.7f;
    /// <summary>How deep the feet of a body that rests at the surface are (m), and how fast it settles there (the share of the way, each second).</summary>
    public float Rest = 1.5f, Settle = 3f;
    /// <summary>The fastest a body that does nothing rises (m/s).</summary>
    public float Rise = 0.6f;
    /// <summary>The speeds of a breaststroke, a sidestroke and going straight up or down (m/s), and how much faster it all is in a hurry.</summary>
    public float Breast = 1.5f, Side = 1.2f, Dive = 1.2f, Hurry = 1.5f;
    /// <summary>How fast a stroke changes the speed (m/s^2), and the share of the square of its speed that the water takes (each m).</summary>
    public float Stroke = 4f, Drag = 0.5f;
    /// <summary>At the surface one dives by looking down more than this (degrees). Once this far under (m), one swims just the way one looks.</summary>
    public float DiveLook = 35f, Under = 0.4f;
    /// <summary>The speed of a leap out of the water (m/s).</summary>
    public float Leap = 4f;
    /// <summary>How fast a swimmer turns (degrees a second), and how much more sideways than forward they go for a sidestroke.</summary>
    public float Turn = 200f, Aside = 2f;
    /// <summary>Half the width of a body, and how high its head is over its feet (m).</summary>
    public float Radius = 0.35f, Head = 1.65f;

    /// <summary>The skill that keeps a swimmer up.</summary>
    public ProtoId<SkillPrototype> Skill = "Swimming";
    /// <summary>How long (s) a swimmer stays up until it is rolled again, and how long one who went under does.</summary>
    public float CheckSeconds = 20f, SinkSeconds = 5f;
    /// <summary>What moves those two rolls in a flat sea, and by how much more each metre of waves does.</summary>
    public int Difficulty = -80, SinkDifficulty = -60, WaveDifficulty = 5;
    /// <summary>How much a person of usual strength swims with as if it were nothing (kg), and how much harder each kilogram over that makes
    /// the rolls. Someone twice as strong feels half the weight.</summary>
    public float FreeLoad = 3f, LoadDifficulty = 2f;
    /// <summary>How fast one goes down who can't stay up (m/s).</summary>
    public float Sink = 0.5f;
    /// <summary>The oxygen that a stroke and going under take, as many times what walking does.</summary>
    public float StrokeEffort = 1f, SinkEffort = 2.5f;

    /// <summary>How much harder what someone has on them makes the rolls.</summary>
    /// <param name="strength">As many times a usual person's.</param>
    public float Burden(float kilograms, float strength) => MathF.Max(0f, kilograms / MathF.Max(0.01f, strength) - FreeLoad) * LoadDifficulty;
}
