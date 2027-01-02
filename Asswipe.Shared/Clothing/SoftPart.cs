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
    Holster,
    /// <summary>A stiff shell over the head that goes where the head goes. It can have a brim and holes for the eyes and the mouth.</summary>
    Helmet,
    /// <summary>A comb of hair, or a plain solid one, that stands on a helmet, lengthwise or from ear to ear.</summary>
    Crest,
    /// <summary>A band round the neck, standing up or folded down over the shoulders.</summary>
    Collar,
    /// <summary>A flat piece that lies on whatever is under it: a pocket, a lapel, a tie. Small, round and in rows it is buttons or rivets.</summary>
    Panel,
    /// <summary>A strap round both arms.</summary>
    Band,
    /// <summary>A flowing cape or cloak draped from the neck and shoulders down the back, flaring and billowing freely.</summary>
    Cape,
    /// <summary>A pair of shoes or boots round the feet and up the legs, or only the soles of them.</summary>
    Shoe,
    /// <summary>A pair of socks, close to the skin.</summary>
    Sock,
    /// <summary>Goes round the face: a mask, a scarf over the nose and mouth, or a strap.</summary>
    Mask,
    /// <summary>A diagonal cross-body strap (bandolier, baldric, sash, or sling) wrapping from shoulder to opposite hip with optional cartridge loops.</summary>
    Bandolier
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

    /// <summary>How long the fur on it is. 0 is plain cloth. What has fur doesn't flutter.</summary>
    [Dial("Fur length", 0f, 0.07f, Shirt, Pants, Belt, Suit, Coif, Helmet, SoftKind.Collar, Panel, Band, Shoe)] public float Fur;
    /// <summary>0 stands up as wool does, 1 lies flat.</summary>
    [Dial("Fur lies flat", 0f, 1f, Shirt, Pants, Belt, Suit, Coif, Helmet, SoftKind.Collar, Panel, Band, Shoe, Share = true)] public float FurLies = 0.5f;

    /// <summary>Share of the way from the shoulder to the wrist.</summary>
    [Dial("Sleeve length", 0f, 1f, Shirt, Suit, Share = true)] public float Sleeve = 1f;
    /// <summary>How much wider the sleeve is at its end.</summary>
    [Dial("Sleeve flare", 0f, 0.25f, Shirt, Suit)] public float SleeveFlare;
    /// <summary>How far down the front the neckline goes.</summary>
    [Dial("Neckline depth", 0f, 0.5f, Shirt, Suit)] public float NeckDrop = 0.03f;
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
    [Dial("Strap width", 0.01f, 0.25f, Belt, Band, Bandolier)] public float Width = 0.045f;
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

    /// <summary>How far in from the shoulder joint it ends, for what has no sleeves. 0 leaves that to the sleeve.</summary>
    [Dial("Armhole", 0f, 0.2f, Shirt)] public float Armhole;
    /// <summary>A round hole for the neck instead of an edge at one height, so that it goes over the shoulders.</summary>
    [Dial("Round neck hole", 0f, 0.2f, Shirt)] public float NeckHole;
    /// <summary>How much tighter it is at the waist, as if a belt pulled it in.</summary>
    [Dial("Pulled in at waist", 0f, 1f, Shirt, Suit, Share = true)] public float Cinch;
    /// <summary>How much of what hangs below the waist goes into the trousers, if they are worn over it.</summary>
    [Dial("Tucked into trousers", 0f, 1f, Shirt, Share = true)] public float Tuck;
    /// <summary>1 doesn't flutter at all, as if there were plates in it.</summary>
    [Dial("Stiffness", 0f, 1f, Shirt, Pants, Suit, Cape, Share = true)] public float Stiff;
    /// <summary>It is open in front from the hem up to here, over the hem.</summary>
    [Dial("Open from hem up", 0f, 1.5f, Shirt)] public float Slit;
    [Dial("Opening at hem", 0f, 0.4f, Shirt)] public float SlitWidth = 0.1f;

    /// <summary>It lies on every part with a lower number. The cloth itself is 0.</summary>
    [Dial("Lies on top (1 to 9)", 1f, 9f, Crest, SoftKind.Collar, Panel, Band, Belt, Cape, Mask, Bandolier, Plain = true)] public float Stack = 1f;

    /// <summary>How far above the brow (+) or below it (-) the rim is, in front, at the ears and behind.</summary>
    [Dial("Rim in front", -0.3f, 0.015f, Helmet)] public float RimFront;
    [Dial("Rim at the ears", -0.3f, 0.015f, Helmet)] public float RimSide = -0.08f;
    [Dial("Rim behind", -0.3f, 0.015f, Helmet)] public float RimBack = -0.08f;
    /// <summary>How far a brim sticks out of the rim, in front, at the ears and behind.</summary>
    [Dial("Brim in front", 0f, 0.15f, Helmet)] public float BrimFront;
    [Dial("Brim at the ears", 0f, 0.15f, Helmet)] public float BrimSide;
    [Dial("Brim behind", 0f, 0.2f, Helmet)] public float BrimBack;
    [Dial("Brim slope (degrees)", -20f, 90f, Helmet, Plain = true)] public float BrimSlope = 20f;
    /// <summary>How much less it slopes behind. More than the slope turns it up there.</summary>
    [Dial("Brim turned up behind (degrees)", 0f, 90f, Helmet, Plain = true)] public float BrimUp;
    /// <summary>How far three sides of it are turned up against the crown, with corners in front and behind left and right.</summary>
    [Dial("Brim folded up on 3 sides (degrees)", 0f, 130f, Helmet, Plain = true)] public float BrimFold;
    /// <summary>It is only the outer part of a brim from here on, as a trim.</summary>
    [Dial("Only the brim's edge, from", 0f, 0.98f, Helmet, Share = true)] public float BrimFrom;
    /// <summary>How much higher the top is than the head needs, and how pointed. Less than 0 is flatter, as on a hat.</summary>
    [Dial("Crown height", 0f, 0.15f, Helmet)] public float Crown;
    [Dial("Crown point", -1f, 1f, Helmet, Share = true)] public float Peak;
    /// <summary>How far the crown stands out over the part below the brow, and the edge down its middle.</summary>
    [Dial("Step at the brow", 0f, 0.03f, Helmet)] public float Step;
    [Dial("Middle ridge", 0f, 0.03f, Helmet)] public float Keel;
    /// <summary>A crease along the top of a hat, and how far its crown is pinched in on both sides in front.</summary>
    [Dial("Crease on top", 0f, 0.08f, Helmet)] public float Dent;
    [Dial("Pinched in front", 0f, 0.05f, Helmet)] public float Pinch;
    /// <summary>It is only a band that ends this far above the brow. 0 has a whole crown.</summary>
    [Dial("Only a band, up to", 0f, 0.1f, Helmet)] public float BandTop;
    /// <summary>How much the rim runs down to a point in front instead of staying level there.</summary>
    [Dial("Rim point in front", 0f, 1f, Helmet, Share = true)] public float RimPoint;
    /// <summary>How much wider it gets from the brow down.</summary>
    [Dial("Widens downward", -0.06f, 0.08f, Helmet)] public float Widen;
    [Dial("Ear bulge", 0f, 0.05f, Helmet)] public float EarBulge;
    /// <summary>Half the width and height of an eye hole. No width: no holes.</summary>
    [Dial("Eye hole width", 0f, 0.08f, Helmet, Mask)] public float EyeWidth;
    [Dial("Eye hole height", 0f, 0.05f, Helmet, Mask)] public float EyeHeight = 0.02f;
    [Dial("Eyes apart", 0.02f, 0.1f, Helmet, Mask)] public float EyeApart = 0.05f;
    [Dial("Eyes below brow", 0f, 0.12f, Helmet, Mask)] public float EyeDown = 0.04f;
    /// <summary>The gap between the cheeks, from the eyes down, and the nose guard that hangs in it.</summary>
    [Dial("Mouth gap", 0f, 0.1f, Helmet, Mask)] public float MouthGap;
    [Dial("Nose guard width", 0f, 0.04f, Helmet, Mask)] public float NoseWidth;
    [Dial("Nose guard length", 0f, 0.15f, Helmet, Mask)] public float NoseLength;

    /// <summary>Where a crest begins and ends, in degrees over the head from the brow.</summary>
    [Dial("Starts at (degrees)", -60f, 90f, Crest, Plain = true)] public float CrestFrom = -10f;
    [Dial("Ends at (degrees)", 60f, 230f, Crest, Plain = true)] public float CrestTo = 180f;
    [Dial("Crest height", 0.01f, 0.35f, Crest)] public float CrestHeight = 0.1f;
    [Dial("Crest width", 0.005f, 0.12f, Crest)] public float CrestWidth = 0.035f;
    [Dial("Holder height", 0f, 0.1f, Crest)] public float CrestGap;
    /// <summary>0 goes from front to back, 90 from ear to ear.</summary>
    [Dial("Turned (degrees)", -90f, 90f, Crest, Plain = true)] public float CrestTurn;

    /// <summary>How thick its hair is. 0 is a plain solid comb.</summary>
    [Dial("Hair", 0f, 1f, Crest, Share = true)] public float Hair;
    /// <summary>How far the hair hangs down past the end of it.</summary>
    [Dial("Hair hangs behind", 0f, 0.5f, Crest)] public float HairTail;

    [Dial("Collar base", -0.1f, 0.1f, SoftKind.Collar)] public float Base;
    [Dial("Stands up", 0.005f, 0.12f, SoftKind.Collar)] public float Stand = 0.04f;
    /// <summary>How far it is folded down again.</summary>
    [Dial("Folds down", 0f, 0.2f, SoftKind.Collar)] public float Fall = 0.06f;
    [Dial("Folds out", 0f, 0.15f, SoftKind.Collar)] public float Spread = 0.03f;
    /// <summary>Half the gap in front, in degrees round the neck.</summary>
    [Dial("Gap in front (degrees)", 0f, 120f, SoftKind.Collar, Plain = true)] public float Gap = 12f;
    /// <summary>How much longer the fold is in front.</summary>
    [Dial("Collar points", 0f, 0.15f, SoftKind.Collar)] public float Points = 0.02f;
    [Dial("Lower in front", 0f, 0.2f, SoftKind.Collar)] public float Dip = 0.03f;

    /// <summary>Where its middle is: round the body from the front, over the waist, and to the side. With two columns the second is mirrored.</summary>
    [Dial("Round the body (degrees)", -180f, 180f, Panel, Plain = true)] public float Around;
    [Dial("Above the waist", -1.2f, 1.1f, Panel)] public float Above = 0.35f;
    [Dial("To the side", -0.4f, 0.4f, Panel)] public float Aside;
    /// <summary>0 is put on from the side, 90 from above, as on a shoulder.</summary>
    [Dial("From above (degrees)", -90f, 90f, Panel, Plain = true)] public float Pitch;
    [Dial("Turned (degrees)", -180f, 180f, Panel, Plain = true)] public float Turn;
    [Dial("Panel width", 0.003f, 0.6f, Panel)] public float Wide = 0.12f;
    [Dial("Panel length", 0.003f, 1.3f, Panel)] public float Long = 0.15f;
    /// <summary>The width at the bottom, as a share of the width at the top.</summary>
    [Dial("Width at bottom", 0f, 4f, Panel, Share = true)] public float Narrow = 1f;
    [Dial("Pointed bottom", 0f, 0.3f, Panel)] public float Point;
    /// <summary>The bottom is moved sideways.</summary>
    [Dial("Slant", -0.4f, 0.4f, Panel)] public float Slant;
    /// <summary>0 has square corners, 1 is as round as it can be.</summary>
    [Dial("Round corners", 0f, 1f, Panel, Share = true)] public float Round;
    [Dial("Bulge", 0f, 0.1f, Panel)] public float Bulge;
    /// <summary>As many next to each other and above each other, and how far apart.</summary>
    [Dial("Columns", 1f, 60f, Panel, Plain = true)] public float Columns = 1f;
    [Dial("Column step (degrees)", 0f, 180f, Panel, Plain = true)] public float ColumnStep = 30f;
    [Dial("Column gap", 0f, 0.5f, Panel)] public float ColumnGap;
    [Dial("Rows", 1f, 40f, Panel, Plain = true)] public float Rows = 1f;
    [Dial("Row gap", 0f, 0.5f, Panel)] public float RowGap = 0.05f;
    /// <summary>0 lies pinned flat; 1 lets the bottom edge lift and flap freely in the wind (storm flaps, coat yokes, coattails).</summary>
    [Dial("Free-hanging flap", 0f, 1f, Panel, Share = true)] public float Flap;

    /// <summary>Share of the way from the shoulder to the wrist.</summary>
    [Dial("Along the arm", 0.1f, 1f, Band, Share = true)] public float ArmAt = 0.92f;

    /// <summary>How far down the back a cape hangs from the shoulders (m).</summary>
    [Dial("Cape length", 0.25f, 1.65f, Cape)] public float CapeLength = 1.10f;
    /// <summary>Half-angle the cape wraps around the shoulders from center back (degrees).</summary>
    [Dial("Shoulder wrap (degrees)", 45f, 170f, Cape, Plain = true)] public float CapeWrap = 122f;
    /// <summary>How much wider the hem flares out toward the bottom (m).</summary>
    [Dial("Hem flare", 0f, 0.65f, Cape)] public float CapeFlare = 0.24f;
    /// <summary>Backward drape sweep from shoulders to hem so the cloak clears belts and legs (m).</summary>
    [Dial("Back sweep", 0f, 0.35f, Cape)] public float CapeSweep = 0.09f;
    /// <summary>Depth of soft vertical pleated folds hanging along the cape (m).</summary>
    [Dial("Pleat folds", 0f, 0.18f, Cape)] public float CapeDrape = 0.045f;

    /// <summary>How high above the ground a shoe ends. A boot goes on up the leg.</summary>
    [Dial("Height", 0.05f, 0.75f, Shoe)] public float ShoeTop = 0.1f;
    /// <summary>It can also begin above the ground, to be an edge or a stripe on another.</summary>
    [Dial("Starts at", 0f, 0.7f, Shoe)] public float ShoeFrom;
    /// <summary>How much lower the top is beside the ankle than over the foot, as in a loafer.</summary>
    [Dial("Lower at the sides", 0f, 0.08f, Shoe)] public float ShoeDip;
    [Dial("Widens at top", 0f, 0.1f, Shoe)] public float ShoeFlare;
    /// <summary>How far the top is folded down again, and how far that stands out.</summary>
    [Dial("Top folds down", 0f, 0.25f, Shoe)] public float ShoeFold;
    [Dial("Fold stands out", 0f, 0.08f, Shoe)] public float ShoeFoldOut;
    [Dial("Longer toe", 0f, 0.1f, Shoe)] public float ToeLong = 0.01f;
    [Dial("Pointed toe", 0f, 1f, Shoe, Share = true)] public float ToePoint = 0.2f;
    /// <summary>It is only a sole this thick. 0 is a whole shoe.</summary>
    [Dial("Only a sole, up to", 0f, 0.06f, Shoe)] public float SoleTop;
    /// <summary>It is only the back part of a sole, as a share of the foot.</summary>
    [Dial("Only the heel", 0f, 0.6f, Shoe, Share = true)] public float HeelOnly;

    /// <summary>Where a sock ends above the ground. It can also begin above it, to be a stripe on another.</summary>
    [Dial("Height", 0.06f, 0.7f, Sock)] public float SockTop = 0.3f;
    [Dial("Starts at", 0f, 0.68f, Sock)] public float SockFrom;

    /// <summary>The edges of a mask above the brow (+) or below it (-), in front and behind.</summary>
    [Dial("Top in front", -0.2f, 0.1f, Mask)] public float MaskTop = 0.03f;
    [Dial("Top behind", -0.2f, 0.1f, Mask)] public float MaskTopBack = 0.03f;
    [Dial("Bottom in front", -0.35f, 0.09f, Mask)] public float MaskBottom = -0.1f;
    [Dial("Bottom behind", -0.35f, 0.09f, Mask)] public float MaskBottomBack = -0.05f;
    /// <summary>How far round it goes to each side. 180 is all the way.</summary>
    [Dial("Goes round (degrees)", 10f, 180f, Mask, Plain = true)] public float MaskWrap = 180f;
    [Dial("Point in front", 0f, 0.2f, Mask)] public float MaskPoint;
    /// <summary>How much higher it is on the left than on the right.</summary>
    [Dial("Higher on one side", -0.1f, 0.1f, Mask)] public float MaskTilt;
    /// <summary>1 hangs down from the nose, and 0 goes in under it and the chin.</summary>
    [Dial("Hangs from the nose", 0f, 1f, Mask, Share = true)] public float MaskHang;

    /// <summary>-1 = right shoulder to left hip, 0 = double X-cross bandolier, +1 = left shoulder to right hip.</summary>
    [Dial("Side (-1 right, 0 X, 1 left)", -1f, 1f, Bandolier, Plain = true)] public float StrapSide = 1f;
    /// <summary>How far above (+) or below (-) the waist the opposite hip end sits (m).</summary>
    [Dial("Hip height", -0.15f, 0.20f, Bandolier)] public float Drop = -0.02f;
    /// <summary>Number of cartridge loops / ammo pouches spaced evenly along the front diagonal strap.</summary>
    [Dial("Cartridge loops", 0f, 24f, Bandolier, Plain = true)] public float Loops = 12f;
    /// <summary>Width of each cartridge loop / ammo pouch along the strap (m).</summary>
    [Dial("Loop size", 0.008f, 0.065f, Bandolier)] public float LoopSize = 0.020f;
    /// <summary>How far each cartridge loop / ammo pouch protrudes outward (m).</summary>
    [Dial("Loop depth", 0f, 0.045f, Bandolier)] public float LoopBulge = 0.015f;

    /// <summary>What lies flat on the ground when nobody wears it. A helmet keeps its shape.</summary>
    public static bool IsStiff(SoftKind kind) => kind is Helmet or Crest;
}
