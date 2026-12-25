using YamlDotNet.Serialization;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Prototypes.Graphics;

/// <summary>How strong what happens to the lit picture is: reflections, glowing air, and what a camera's lens does.</summary>
public sealed class PictureEffectsPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")]
    public string ID { get; set; } = DefaultId;

    /// <summary>Surfaces rougher than this mirror nothing in particular, only the light from that side.</summary>
    public float MirrorRoughness = 0.5f;
    /// <summary>How far (m) mirrored things may be.</summary>
    public float MirrorReach = 300f;
    public float MirrorStrength = 1f;

    /// <summary>Share of a lamp's light that a metre of air throws at the camera.</summary>
    public float Halo = 0.006f;

    /// <summary>Brighter than this spreads (walls in a well lit room are around 2), and how gently that starts.</summary>
    public float BloomFrom = 4f, BloomSoftness = 1.5f;
    public float Bloom = 0.35f;
    /// <summary>How much each wider ring of the bloom counts.</summary>
    public float BloomSpread = 0.6f;
    /// <summary>How many times brighter the sun itself is than its light on us. The more, the wider it glows.</summary>
    public float SunGlow = 3000f;
    /// <summary>Glare: the glow and the streak from side to side that the lens gives every light but the sun, in its own colour. How strong for a lamp of intensity 1, the most
    /// it gets, and at what distance (m) half of it is left.</summary>
    public float Glare = 2f, GlareMost = 16f, GlareReach = 25f;
    /// <summary>How wide the glow of the strongest is, as a share of the picture's height, and how many times longer half its streak is.</summary>
    public float GlareSize = 0.3f, GlareStreak = 3.5f;
    /// <summary>How big a lamp's bulb is taken to be (m).</summary>
    public float BulbRadius = 0.07f;
    /// <summary>The glare of the full moon by night, and that of a shot and for how long (s).</summary>
    public float MoonGlare = 2.5f, ShotGlare = 16f, ShotGlareTime = 0.07f;

    /// <summary>Brighter than this makes lens flares, and the most that counts.</summary>
    public float FlareFrom = 8f, FlareMost = 12f;
    public float Flare = 0.12f;
    public float LensDirt = 0.6f;
    /// <summary>How much darker the corners of the picture are.</summary>
    public float DarkCorners = 0.18f;
    /// <summary>With one eye lost: how far past the middle one still sees to that side, and how soft the edge of the dark is, as shares of the picture's width.</summary>
    public float OneEyeReach = 0.14f, OneEyeSoftness = 0.1f;
    /// <summary>The picture gets paler and darker from the edges in when the body has less than this share of its blood, and is at its worst at that share.</summary>
    public float BloodLowFrom = 0.92f, BloodLowTo = 0.55f;
    /// <summary>How much color is left then.</summary>
    public float BloodlessColor = 0.05f;
    /// <summary>What one who is knocked out still sees: half the width and height of the spot in the middle, as shares of the picture's height, how much of the light is left there (0.21 looks half as bright), and seconds until it is down to that.</summary>
    public float OutWidth = 0.18f, OutHeight = 0.09f, OutLight = 0.21f, OutTime = 0.8f;
    /// <summary>How strong the red at the edges is in pain, and seconds until it is there, and until it is gone.</summary>
    public float PainRed = 0.8f, PainComes = 0.3f, PainGoes = 1.5f;
    /// <summary>How much of <see cref="PainRed"/> there is at first. The rest comes as the pain wears the body down.</summary>
    public float PainAtFirst = 0.6f;

    /// <summary>Widest blur of what is out of focus, as a share of the picture's height: behind, and while aiming down sights behind and in front.</summary>
    public float BlurBehind = 0.0025f, AimBlurBehind = 0.008f, AimBlurInFront = 0.01f;
    /// <summary>Sharp from this share of the distance to what is looked at up to this many times it.</summary>
    public float SharpFrom = 0.6f, SharpTo = 2.5f;
    /// <summary>Seconds until the eye has got used to another distance.</summary>
    public float FocusTime = 0.25f;

    /// <summary>The hot air a shot leaves: how wide (m), how far it rises, how strong, and for how long (s).</summary>
    public float ShotHeatRadius = 0.12f, ShotHeatRise = 0.4f, ShotHeat = 1f, ShotHeatTime = 0.6f;

    /// <summary>Seconds until a lens that came out of the water is dry.</summary>
    public float LensDries = 9f;
    /// <summary>How far drops on the lens bend light, and how many fit in the picture's height.</summary>
    public float DropsBend = 0.06f, DropsAcross = 14f;
}
