using System.Numerics;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>Procedural layered hair-card presets (Tier 3 long hair, beards, manes, ruffs, and tail plumes).</summary>
public enum HairCardPreset : byte
{
    None = 0,
    ShortHair = 1,
    ShaggyHair = 2,
    LongHair = 3,
    Beard = 4,
    Mane = 5,
    WolfRuff = 6,
    TailPlume = 7
}

/// <summary>
/// Zero-texture procedural hair-card settings for a creature or human character.
/// Generates layered, V-creased curved polygon hair ribbons skinned to the head/neck/spine/tail bones,
/// shaded with procedural per-card hair strands, Bayer-dithered feathered tips, and Kajiya-Kay dual-lobe sheen.
/// </summary>
public sealed class CreatureHair
{
    public HairCardPreset Preset { get; set; } = HairCardPreset.None;
    /// <summary>Ribbon length in metres (e.g. 0.08 m short hair, 0.28 m long hair/mane).</summary>
    public float Length { get; set; } = 0.16f;
    /// <summary>Base width of each hair card ribbon in metres.</summary>
    public float CardWidth { get; set; } = 0.036f;
    /// <summary>Number of layered hair cards generated across the target region.</summary>
    public int CardCount { get; set; } = 72;
    /// <summary>0..1 wave/curl amplitude along the hair ribbon.</summary>
    public float Curl { get; set; } = 0.25f;
    /// <summary>Linear RGB root color.</summary>
    public Vector3 RootColor { get; set; } = new(0.14f, 0.09f, 0.06f);
    /// <summary>Linear RGB tip color (slightly warmer/lighter for natural sunlit hair).</summary>
    public Vector3 TipColor { get; set; } = new(0.32f, 0.21f, 0.13f);
    public int Seed { get; set; } = 17;

    public bool Active => Preset != HairCardPreset.None && Length > 0.01f && CardCount > 0;

    public static CreatureHair? FromPreset(HairCardPreset preset) => preset switch
    {
        HairCardPreset.ShortHair => new CreatureHair
        {
            Preset = HairCardPreset.ShortHair, Length = 0.095f, CardWidth = 0.028f, CardCount = 134, Curl = 0.16f,
            RootColor = new(0.11f, 0.07f, 0.045f), TipColor = new(0.26f, 0.17f, 0.10f), Seed = 11
        },
        HairCardPreset.ShaggyHair => new CreatureHair
        {
            Preset = HairCardPreset.ShaggyHair, Length = 0.175f, CardWidth = 0.030f, CardCount = 152, Curl = 0.24f,
            RootColor = new(0.11f, 0.07f, 0.042f), TipColor = new(0.28f, 0.18f, 0.10f), Seed = 23
        },
        HairCardPreset.LongHair => new CreatureHair
        {
            Preset = HairCardPreset.LongHair, Length = 0.34f, CardWidth = 0.031f, CardCount = 188, Curl = 0.20f,
            RootColor = new(0.10f, 0.065f, 0.04f), TipColor = new(0.27f, 0.17f, 0.095f), Seed = 37
        },
        HairCardPreset.Beard => new CreatureHair
        {
            Preset = HairCardPreset.Beard, Length = 0.13f, CardWidth = 0.044f, CardCount = 72, Curl = 0.36f,
            RootColor = new(0.11f, 0.07f, 0.045f), TipColor = new(0.25f, 0.16f, 0.095f), Seed = 41
        },
        HairCardPreset.Mane => new CreatureHair
        {
            Preset = HairCardPreset.Mane, Length = 0.26f, CardWidth = 0.078f, CardCount = 96, Curl = 0.28f,
            RootColor = new(0.08f, 0.045f, 0.025f), TipColor = new(0.32f, 0.20f, 0.11f), Seed = 53
        },
        HairCardPreset.WolfRuff => new CreatureHair
        {
            Preset = HairCardPreset.WolfRuff, Length = 0.22f, CardWidth = 0.076f, CardCount = 104, Curl = 0.24f,
            RootColor = new(0.10f, 0.065f, 0.04f), TipColor = new(0.68f, 0.58f, 0.44f), Seed = 67
        },
        HairCardPreset.TailPlume => new CreatureHair
        {
            Preset = HairCardPreset.TailPlume, Length = 0.30f, CardWidth = 0.068f, CardCount = 64, Curl = 0.28f,
            RootColor = new(0.12f, 0.08f, 0.05f), TipColor = new(0.45f, 0.34f, 0.22f), Seed = 79
        },
        _ => null
    };
}
