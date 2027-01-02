using System.Numerics;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>Quick fur/coat presets available in the Creature Editor.</summary>
public enum FurPreset : byte
{
    None = 0,
    Short = 1,
    Plush = 2,
    Shaggy = 3,
    Wool = 4
}

/// <summary>
/// Bone-local zero-texture fur paint/trim brush stamp stored on a <see cref="CreaturePrototype"/>.
/// Because each stamp is anchored in a bone's bind-pose frame (like <see cref="ClayBall"/>), painted beards, manes,
/// tufts, or shaved patches automatically move and stretch when the creature's clay is reshaped.
/// </summary>
public sealed class FurBrushStroke
{
    public string Bone { get; set; } = string.Empty;
    public Vector3 LocalPos { get; set; }
    /// <summary>World-metre influence radius of the brush stamp.</summary>
    public float Radius { get; set; } = 0.08f;
    /// <summary>Target fur length multiplier in this brush region (0 = shaved/bald, 1 = normal, up to 2 = long tuft/mane).</summary>
    public float LengthScale { get; set; } = 1.25f;
}

/// <summary>
/// Procedural shell-textured fur/coat settings for a creature body or individual <see cref="CreatureJoint"/>.
/// Uses zero extra textures — the GPU hashes 3D bind-pose coordinates into clumped tapered strands with distance-scaled
/// shell LOD, root-to-tip self-shadowing, and live mud/blood wetness integration.
/// </summary>
public sealed class CreatureFur
{
    /// <summary>Fur strand length in metres (0 = bald; typical shell fur 0.008..0.055 m).</summary>
    public float Length { get; set; }
    /// <summary>Procedural 3D strand frequency (strands per metre, typically 70..220).</summary>
    public float Density { get; set; } = 125f;
    /// <summary>0..1 tuft clumping pull toward coarser clump centers.</summary>
    public float Clumpiness { get; set; } = 0.65f;
    /// <summary>0..1 quadratic gravity/comb droop along the fur length.</summary>
    public float Droop { get; set; } = 0.45f;
    /// <summary>0.25..1.0 strand base thickness inside each cell.</summary>
    public float Thickness { get; set; } = 0.80f;
    /// <summary>Close-up shell layer count (automatically stepped down by camera distance LOD).</summary>
    public int Shells { get; set; } = 14;
    /// <summary>Optional sunlit fur tip tint (linear RGB). When TipMix == 0, derived automatically from skin/paint color.</summary>
    public Vector3 TipColor { get; set; } = new(0.88f, 0.82f, 0.72f);
    /// <summary>0..1 blend toward <see cref="TipColor"/> at the strand tips.</summary>
    public float TipMix { get; set; } = 0.35f;

    public bool Active => Length > 0.001f;

    public static CreatureFur? FromPreset(FurPreset preset) => preset switch
    {
        FurPreset.Short => new CreatureFur { Length = 0.018f, Density = 240f, Clumpiness = 0.48f, Droop = 0.68f, Thickness = 0.90f, Shells = 12, TipMix = 0.25f },
        FurPreset.Plush => new CreatureFur { Length = 0.044f, Density = 185f, Clumpiness = 0.72f, Droop = 0.78f, Thickness = 0.92f, Shells = 18, TipMix = 0.38f },
        FurPreset.Shaggy => new CreatureFur { Length = 0.068f, Density = 145f, Clumpiness = 0.84f, Droop = 0.98f, Thickness = 0.90f, Shells = 20, TipMix = 0.44f },
        FurPreset.Wool => new CreatureFur { Length = 0.048f, Density = 160f, Clumpiness = 0.92f, Droop = 0.24f, Thickness = 0.95f, Shells = 18, TipMix = 0.34f },
        _ => null
    };

    public FurPreset GuessPreset()
    {
        if (!Active) return FurPreset.None;
        if (Length <= 0.022f) return FurPreset.Short;
        if (Clumpiness >= 0.86f && Droop <= 0.32f) return FurPreset.Wool;
        if (Length >= 0.054f) return FurPreset.Shaggy;
        return FurPreset.Plush;
    }
}
