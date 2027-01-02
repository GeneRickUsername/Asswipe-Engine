using System.Numerics;
using Asswipe.Shared.Components.Graphics;
using static Asswipe.Shared.Clothing.SoftKind;

namespace Asswipe.Shared.Clothing;

/// <summary>What a soft part covers.</summary>
public enum SoftKind : byte
{
    Shirt,
    Pants,
    Belt,
    /// <summary>A shirt and pants in one.</summary>
    Suit,
    /// <summary>A hood over the head, neck and shoulders, open at the face.</summary>
    Coif,
    /// <summary>A tapered hollow blade sheath swept along +Z (blade edge along +Y, flat face along +X).</summary>
    Scabbard,
    /// <summary>An open-top contoured firearm/tool holster pocket swept along +Z.</summary>
    Holster
}

/// <summary>
/// Clothing that is worked out from the wearer's own body: it is cut from the skin along clean edges, lifted off it, and then bends with it. Lengths are
/// in meters on the body in its rest pose, and shares go from 0 to 1 along a limb. A number that means nothing for the kind is ignored.
/// </summary>
public sealed class SoftPart
{
    public SoftKind Kind;
    /// <summary>Takes away a part that the parent has.</summary>
    public bool Off;

    /// <summary>How it looks.</summary>
    public SurfaceMaterial Surface = SurfaceMaterial.Cloth;
    public Vector3 Color = new(0.30f, 0.32f, 0.36f);
    /// <summary>The second color of the weave, or what is between the rings of mail.</summary>
    public Vector3 Accent = new(0.22f, 0.24f, 0.28f);
    [Dial("Pattern per meter", 0.5f, 40f, Plain = true)] public float Pattern = 6f;
    [Dial("Dirt", 0f, 1f, Share = true)] public float Dirt;

    /// <summary>The layer material that a hit has to go through. Empty: it protects from nothing.</summary>
    public string Material = "Cloth";
    [Dial("Protection (mm)", 0f, 40f, Plain = true)] public float ThicknessMm = 1f;

    /// <summary>How thick it looks.</summary>
    [Dial("Thickness", 0.001f, 0.04f)] public float Thickness = 0.003f;
    /// <summary>How far it stays off the skin.</summary>
    [Dial("Looseness", 0f, 0.12f)] public float Loose = 0.008f;
    /// <summary>0 follows every hollow of the body, 1 goes straight across them.</summary>
    [Dial("Smoothness", 0f, 1f, Share = true)] public float Smooth = 0.3f;

    /// <summary>Share of the way from the shoulder to the wrist.</summary>
    [Dial("Sleeve length", 0f, 1f, Shirt, Suit, Share = true)] public float Sleeve = 1f;
    /// <summary>How much wider the sleeve is at its end.</summary>
    [Dial("Sleeve flare", 0f, 0.25f, Shirt, Suit)] public float SleeveFlare;
    /// <summary>How far down the front the neckline goes.</summary>
    [Dial("Neckline depth", 0f, 0.35f, Shirt, Suit)] public float NeckDrop = 0.03f;
    /// <summary>Half the width of the neckline where it is widest.</summary>
    [Dial("Neckline width", 0.04f, 0.16f, Shirt, Suit)] public float NeckWidth = 0.08f;
    /// <summary>How far up the neck it goes.</summary>
    [Dial("Collar height", -0.04f, 0.09f, Shirt, Suit)] public float Collar;
    /// <summary>How far it hangs below the waist. Past the crotch it is a skirt.</summary>
    [Dial("Length below waist", -0.3f, 1f, Shirt)] public float Tail = 0.08f;
    /// <summary>How much wider it is at the bottom.</summary>
    [Dial("Hem flare", 0f, 0.4f, Shirt)] public float TailFlare;

    /// <summary>How far above the waist it goes.</summary>
    [Dial("Rise above waist", -0.12f, 0.3f, Pants)] public float Rise;
    /// <summary>Share of the way from the crotch to the ankle. Over 1 it hangs over the foot.</summary>
    [Dial("Leg length", 0f, 1.12f, Pants, Suit, Share = true)] public float Leg = 1f;
    /// <summary>How much wider the leg is at its end.</summary>
    [Dial("Leg flare", 0f, 0.3f, Pants, Suit)] public float Flare;
    /// <summary>Share of the way down the leg or sleeve where it starts to widen.</summary>
    [Dial("Flare starts at", 0f, 0.95f, Pants, Suit, Shirt, Share = true)] public float FlareFrom = 0.5f;

    /// <summary>How far above the waist its middle is.</summary>
    [Dial("Height on waist", -0.15f, 0.35f, Belt)] public float Height;
    [Dial("Belt width", 0.01f, 0.25f, Belt)] public float Width = 0.045f;
    /// <summary>How much lower it hangs in front than behind.</summary>
    [Dial("Front droop", -0.1f, 0.15f, Belt)] public float Droop;

    /// <summary>Half the width of the opening for the face.</summary>
    [Dial("Face width", 0.02f, 0.11f, Coif)] public float FaceWidth = 0.075f;
    /// <summary>Half the height of the opening for the face.</summary>
    [Dial("Face height", 0.01f, 0.13f, Coif)] public float FaceHeight = 0.1f;
    [Dial("Face opening up", -0.06f, 0.06f, Coif)] public float FaceUp;
    /// <summary>How far it goes down from the base of the neck.</summary>
    [Dial("Mantle length", -0.05f, 0.16f, Coif)] public float Mantle = 0.1f;
    [Dial("Mantle flare", 0f, 0.1f, Coif)] public float MantleFlare;

    /// <summary>Length of a scabbard or holster from mouth (Z=0) to tip (+Z), in meters.</summary>
    [Dial("Sheath length", 0.12f, 1.40f, Scabbard, Holster)] public float Length = 0.78f;
    /// <summary>Internal throat width along the blade-edge / grip-spine (+Y) axis (m).</summary>
    [Dial("Throat width", 0.016f, 0.14f, Scabbard, Holster)] public float BladeWidth = 0.056f;
    /// <summary>Internal throat thickness along the flat-face (+X) axis (m).</summary>
    [Dial("Throat depth", 0.008f, 0.06f, Scabbard, Holster)] public float BladeDepth = 0.022f;
    /// <summary>Tip width as a share of throat width (0.05 = pointed, 1.0 = straight).</summary>
    [Dial("Tip taper", 0.05f, 1f, Scabbard, Holster, Share = true)] public float Taper = 0.42f;
    /// <summary>Gentle longitudinal saber/katana curvature along +Y over the sheath length (m).</summary>
    [Dial("Blade curve", -0.25f, 0.25f, Scabbard)] public float Curve;
    /// <summary>Rolled leather/wood flare at the mouth opening (m).</summary>
    [Dial("Throat lip", 0f, 0.025f, Scabbard, Holster)] public float ThroatFlare = 0.005f;
    /// <summary>Strength of procedural raised spine ribs, welt stitching, and border embossing.</summary>
    [Dial("Embossing", 0f, 1f, Scabbard, Holster, Share = true)] public float Emboss = 0.35f;
}
