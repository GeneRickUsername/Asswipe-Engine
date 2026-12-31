using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>Comm units, and sound where there is little air (<c>- type: commRules</c>).</summary>
public sealed class CommRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")]
    public string ID { get; set; } = DefaultId;

    /// <summary>Channels there are, from 1.</summary>
    public int Channels = 8;
    /// <summary>Seconds between two looks at who has which unit.</summary>
    public float Often = 0.25f;
    /// <summary>From this pressure (kPa) on sound is as loud as ever. It fades to nothing in a vacuum.</summary>
    public float FullPressure = 20f;
    /// <summary>Under this share of its loudness a voice isn't passed on at all.</summary>
    public float Silent = 0.02f;
    /// <summary>Metres within which a body feels a sound without any air: its own, and what it holds or touches.</summary>
    public float Touch = 1.2f;
    /// <summary>How far over its feet the middle of a body is (m).</summary>
    public float BodyMiddle = 0.9f;

    /// <summary>The share of a sound that someone feels through what they stand on, without any air.</summary>
    public float Felt = 0.4f;

    /// <summary>The share of a sound's loudness that gets from one pressure (kPa) to another.</summary>
    public float Share(float from, float to) => Math.Clamp(MathF.Min(from, to) / MathF.Max(FullPressure, 1e-3f), 0f, 1f);

    /// <summary>The share of a sound in something solid that gets to someone on it.</summary>
    /// <param name="here">The pressure round them (kPa).</param>
    /// <param name="stands">They stand on it, rather than float beside it.</param>
    public float SolidShare(float here, bool stands) => MathF.Max(Share(here, here), stands ? Felt : 0f);
}
