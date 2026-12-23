using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Movement;

/// <summary>How bodies move where nothing pulls (<c>- type: floatRules</c>).</summary>
public sealed class FloatRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>How far from its middle a body can push off or hold on to something (m).</summary>
    public float Reach = 1.3f;
    /// <summary>Half the width of a body, and how high its head is over its middle (m).</summary>
    public float Radius = 0.35f, Head = 0.8f;
    /// <summary>How fast the hands move it along something (m/s), and how fast they bring it there (m/s^2).</summary>
    public float PushSpeed = 2f, Push = 6f;
    /// <summary>The speed of a push with the legs (m/s).</summary>
    public float Leap = 4f;
    /// <summary>How fast hands that hold on stop a tumble (radians a second, each second).</summary>
    public float Steady = 8f;
    /// <summary>How fast a body can turn itself the way it looks without touching anything (degrees a second), and how far off its look can be before it does.</summary>
    public float SelfTurn = 60f, LookSlack = 20f;
    /// <summary>The share of its speed that a body keeps when it bumps into something.</summary>
    public float Bounce = 0.2f;
    /// <summary>How far out its mass is on average, and how high over its middle a hit lands (m).</summary>
    public float Gyration = 0.45f, HitHeight = 0.35f;
}
