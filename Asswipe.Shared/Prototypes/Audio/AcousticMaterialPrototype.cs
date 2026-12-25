using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>
/// What a surface does to sound (<c>- type: acousticMaterial</c>). Triples are [low, mid, high]: below about 400 Hz, up to
/// about 4 kHz, and above.
/// </summary>
public sealed class AcousticMaterialPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Share of the energy a bounce loses, 0..1.</summary>
    public Vector3 Absorption = new(0.05f, 0.05f, 0.08f);
    /// <summary>Share of the bounce that scatters instead of mirroring, 0..1. Low = clear echoes, high = a wash.</summary>
    public float Scattering = 0.2f;
    /// <summary>dB lost going through a wall <see cref="Thickness"/> metres thick; every doubling of thickness adds 6 dB.</summary>
    public Vector3 TransmissionLoss = new(30f, 40f, 50f);
    public float Thickness = 0.2f;

    /// <summary>What walking on it and slamming into it sound like (unset: the sound cues' own).</summary>
    public ProtoId<SoundPrototype> Footstep;
    public ProtoId<SoundPrototype> Impact;
    /// <summary>What a loose thing made of it sounds like when it hits something, and it when a loose thing hits it.</summary>
    public ProtoId<SoundPrototype> Knock;
    /// <summary>What a ship sliding along it sounds like; it loops (unset: the impact rules' own).</summary>
    public ProtoId<SoundPrototype> Scrape;
    /// <summary>What wheels that roll over it sound like, and wheels that slide on it. Both loop (unset: the car sounds' own).</summary>
    public ProtoId<SoundPrototype> Roll;
    public ProtoId<SoundPrototype> Skid;
    /// <summary>How much of the other thing's ring it damps, 0..1.</summary>
    public float Softness;

    /// <summary>Share of the energy a bounce keeps.</summary>
    [YamlIgnore] public Vector3 Reflectance => Vector3.Clamp(Vector3.One - Absorption, Vector3.Zero, Vector3.One);
}
