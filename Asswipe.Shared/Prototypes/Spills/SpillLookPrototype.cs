using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Spills;

/// <summary>How spilled liquid is drawn (<c>- type: spillLook</c>). Only for looks: nothing here moves a drop of it.</summary>
public sealed class SpillLookPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>The field's sum at the skin (0..1), and where the skin has risen to its full height.</summary>
    public float Skin = 0.25f, FullAt = 0.5f;
    /// <summary>How far noise eats into the edge, as a part of the field's sum.</summary>
    public float Ragged = 0.22f;
    /// <summary>Extra height (m) of a thin film's rim in its shading, so it catches the light.</summary>
    public float Rim = 0.02f;
    /// <summary>How far off its surface it is drawn (m), so the two never fight in the depth test.</summary>
    public float Lift = 0.003f;
    /// <summary>How much less shows through with each metre of depth.</summary>
    public float Murk = 3f;
    /// <summary>Patches that face within this many degrees, at most this far (m) apart in height, share one level.</summary>
    public float SameAngle = 30f, SameHeight = 0.3f;
    /// <summary>Liquid deeper than this (m) gets a real top instead of being painted on.</summary>
    public float PoolDepth = 0.02f;

    /// <summary>Widest patch (m), and how much wider than its film each is drawn so that covered cells leave no gaps.</summary>
    public float Widest = 0.8f, Widen = 1.15f;
    public float Roughness = 0.05f, Specular = 0.5f;
    /// <summary>The same for powder.</summary>
    public float PowderRoughness = 0.95f, PowderSpecular = 0.1f;

    /// <summary>Seconds for a patch to spread most of the way (63%) to its size.</summary>
    public float SpreadTime = 0.6f;
    /// <summary>Wobbles a second, and how fast they die down (1: no wobble at all).</summary>
    public float WobbleRate = 2.5f, WobbleDamping = 0.25f;
    /// <summary>How hard new liquid shakes a patch, and the most it swells or trails behind (part of its radius; m).</summary>
    public float Splash = 1.5f, MostSwell = 0.15f, MostTrail = 0.1f;

    /// <summary>Seconds a landed drop bulges before it is part of the puddle, and the most of them at once.</summary>
    public float DropTime = 0.4f;
    public int MostDrops = 128;
}
