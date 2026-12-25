using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>The sounds of the sea and of who is in it (<c>- type: waterSounds</c>, id <see cref="DefaultId"/>). Anything unset is silent.</summary>
public sealed class WaterSoundsPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    // ---- things that fall in
    public ProtoId<SoundPrototype> Splash, BigSplash;
    /// <summary>From this mass on (kg) a thing makes the big one.</summary>
    public float BigMass = 200f;
    /// <summary>The slowest speed into the water (m/s) that splashes, and that of a full-volume splash.</summary>
    public float SplashMinSpeed = 1.2f, SplashFullSpeed = 9f, SplashMinVolume = 0.2f;

    // ---- bodies
    /// <summary>Farther from the listener than this (m) nobody is looked after.</summary>
    public float Reach = 80f;
    /// <summary>A step in water that is deeper than <see cref="WadeDepth"/> (m).</summary>
    public ProtoId<SoundPrototype> Wade;
    public float WadeDepth = 0.08f;
    /// <summary>A stroke at the surface, one with the middle of the body deeper than <see cref="UnderDepth"/> (m), and flailing at the surface.</summary>
    public ProtoId<SoundPrototype> Stroke, StrokeUnder, Flail;
    public float UnderDepth = 0.6f;
    /// <summary>How loud treading water is against a stroke.</summary>
    public float TreadVolume = 0.35f;
    public ProtoId<SoundPrototype> Bubbles;
    /// <summary>Seconds between the bubbles of someone calm, and of someone who went under.</summary>
    public float BubblesEvery = 3.5f, PanicEvery = 0.8f;
    /// <summary>Coming up after at least <see cref="GaspAfter"/> seconds, the louder the closer that was to <see cref="GaspFull"/>.</summary>
    public ProtoId<SoundPrototype> Gasp;
    public float GaspAfter = 4f, GaspFull = 40f, GaspMinVolume = 0.35f;

    // ---- the sea. Loops, but for the crests.
    /// <summary>What there is to hear under water, wherever the listener is.</summary>
    public ProtoId<SoundPrototype> Rumble;
    /// <summary>The open sea around the listener, and a wave that breaks out there.</summary>
    public ProtoId<SoundPrototype> OpenSea, Crest;
    /// <summary>Water running up and down a shore, and a wave that breaks on it.</summary>
    public ProtoId<SoundPrototype> Surf, Breaker;
    /// <summary>Waves this high (m) are heard at full volume.</summary>
    public float FullWaves = 2.5f;
    /// <summary>Shores are looked for this far away (m), in <see cref="SurfWays"/> directions, every <see cref="SurfEvery"/> seconds, and the
    /// <see cref="SurfPlaces"/> nearest are heard.</summary>
    public float SurfReach = 350f, SurfEvery = 1f;
    public int SurfWays = 16, SurfPlaces = 4;
    /// <summary>A wave breaks in water that is as deep as the wave is high times this, but at least this deep (m).</summary>
    public float BreakDepth = 1.3f, LeastDepth = 0.25f;
    /// <summary>How deep the water is (m) that the waves on a shore come from.</summary>
    public float SwellDepth = 10f;
    /// <summary>How loud the surf stays between two waves (0..1), and the seconds it takes to come up and to run out.</summary>
    public float SurfQuiet = 0.3f, SurfRise = 0.5f, SurfFall = 2.5f;
    /// <summary>A crest breaks when it is this many times as high as half a usual wave.</summary>
    public float BreaksAt = 0.6f, CrestsAt = 0.9f;
    /// <summary>Where crests are looked for out at sea: this often a second, and this far around (m).</summary>
    public float CrestLooks = 4f, CrestReach = 60f;
    /// <summary>The wind (m/s) from which on crests break out at sea.</summary>
    public float CrestWind = 6f;

    /// <summary>How loud the sea is (0..1) with waves of that height (m).</summary>
    public float Loudness(float waves) => MathF.Sqrt(Math.Clamp(waves / MathF.Max(FullWaves, 0.01f), 0f, 1f));
}
