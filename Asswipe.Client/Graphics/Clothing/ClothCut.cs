using System.Numerics;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>The edges that a soft part can end at.</summary>
public enum ClothEdge : byte { None, Neck, Cuff, Hem, Top, Face }

/// <summary>What of a body a soft part covers. The same answer cuts the cloth and says if a hit meets it.</summary>
public sealed class ClothCut(ClothBody body, SoftPart part)
{
    private const float Out = 10f;

    /// <summary>The lowest that it is cut from the skin. What is asked for below that hangs free.</summary>
    public float Bottom { get; } = part.Kind switch
    {
        SoftKind.Shirt => MathF.Max(body.Waist - part.Tail, body.Crotch + 0.012f),
        SoftKind.Coif => body.NeckBase - part.Mantle,
        SoftKind.Belt => body.Waist + part.Height - part.Width * 0.5f,
        SoftKind.Sock => part.SockFrom,
        _ => float.Lerp(body.Crotch, body.Ankle, MathF.Min(part.Leg, 1f)),
    };

    /// <summary>Where it ends, hanging or not.</summary>
    public float End { get; } = part.Kind switch
    {
        SoftKind.Shirt => body.Waist - part.Tail,
        SoftKind.Coif => body.NeckBase - part.Mantle,
        SoftKind.Belt => body.Waist + part.Height - part.Width * 0.5f,
        SoftKind.Sock => part.SockFrom,
        _ => float.Lerp(body.Crotch, body.Ankle, part.Leg),
    };

    private bool Covers(SoftKind kind) => part.Kind == kind;

    /// <summary>How far inside a point is (m), and the edge that is nearest. Outside it is less than 0.</summary>
    public float Inside(in SkinPoint p, out ClothEdge edge)
    {
        float best = Out;
        edge = ClothEdge.None;
        if (Covers(SoftKind.Belt))
        {
            float droop = part.Droop * Math.Clamp((p.At.Z - body.Middle.Z) / 0.15f, -1f, 1f) * 0.5f;
            Take(part.Width * 0.5f - MathF.Abs(p.At.Y + droop - body.Waist - part.Height) - p.Arm * 4f, ClothEdge.Top, ref best, ref edge);
            return best;
        }
        if (Covers(SoftKind.Sock))
        {
            Take(p.LeftLeg + p.RightLeg > 0.5f ? part.SockTop - p.At.Y : -1f, ClothEdge.Top, ref best, ref edge);
            if (part.SockFrom > 0f) Take(p.At.Y - part.SockFrom, ClothEdge.Cuff, ref best, ref edge);
            return best;
        }
        if (Covers(SoftKind.Coif))
        {
            Take(p.At.Y - Bottom, ClothEdge.Hem, ref best, ref edge);
            var face = body.Face + Vector3.UnitY * part.FaceUp;
            if (p.At.Z > face.Z)
            {
                float a = MathF.Max(0.01f, part.FaceWidth), b = MathF.Max(0.01f, part.FaceHeight);
                float x = (p.At.X - face.X) / a, y = (p.At.Y - face.Y) / b;
                Take((MathF.Sqrt(x * x + y * y) - 1f) * MathF.Min(a, b), ClothEdge.Face, ref best, ref edge);
            }
            return best;
        }

        if (Covers(SoftKind.Shirt) && part.Slit > 0f && p.At.Z > body.Middle.Z)
        {
            float up = End + part.Slit - p.At.Y;
            if (up > 0f) Take(MathF.Abs(p.At.X - body.Middle.X) - part.SlitWidth * 0.5f * up / part.Slit, ClothEdge.Top, ref best, ref edge);
        }

        bool legs = part.Kind is SoftKind.Pants or SoftKind.Suit;
        // An arm hangs beside the body, lower than the hem of a shirt. It is never cut by the hem.
        Take(p.At.Y - Bottom + (legs && part.Kind == SoftKind.Pants ? 0f : p.Arm * 4f), ClothEdge.Hem, ref best, ref edge);
        if (Covers(SoftKind.Pants))
        {
            Take(body.Waist + part.Rise - p.At.Y - p.Arm * 4f, ClothEdge.Top, ref best, ref edge);
            return best;
        }

        float line = body.NeckBase + part.Collar;
        float front = Math.Clamp((p.At.Z - body.Joints[Limb.Head][0].Z) / 0.03f, 0f, 1f);
        if (front > 0f)
        {
            float across = MathF.Abs(p.At.X - body.Middle.X) / MathF.Max(0.01f, part.NeckWidth);
            line -= (part.NeckDrop + MathF.Max(0f, part.Collar)) * MathF.Max(0f, 1f - across) * MathF.Min(1f, part.NeckDrop / 0.03f) * front;
        }
        float open = line - p.At.Y;
        if (Covers(SoftKind.Shirt) && part.NeckHole > 0f)
        {
            // It goes over the shoulders, however high they are, and the hole is round.
            var neck = body.Joints[Limb.Head][0];
            line = body.NeckBase - float.Lerp(0.02f, MathF.Max(0.02f, part.NeckDrop), front);
            float round = new Vector2(p.At.X - neck.X, p.At.Z - neck.Z).Length() - part.NeckHole;
            open = MathF.Max(round, line - p.At.Y);
            if (p.Head > 0.5f) open = MathF.Min(open, 0.5f - p.Head);
        }
        Take(open, ClothEdge.Neck, ref best, ref edge);
        Sleeve(Limb.LeftArm, p, p.LeftArm, ref best, ref edge);
        Sleeve(Limb.RightArm, p, p.RightArm, ref best, ref edge);
        return best;
    }

    private void Sleeve(Limb arm, in SkinPoint p, float share, ref float best, ref ClothEdge edge)
    {
        if (part.Kind == SoftKind.Shirt && part.Armhole > 0f)
        {
            // Straight down from the shoulder, and then wider, so that the chest and the back stay covered.
            var joint = body.Joints[arm][0];
            float side = MathF.Sign(joint.X - body.Middle.X), wide = (joint.X - body.Middle.X) * side - part.Armhole + MathF.Max(0f, joint.Y - p.At.Y - 0.06f) * 0.5f;
            Take(wide - (p.At.X - body.Middle.X) * side + MathF.Max(0f, 0.15f - share) * 2f, ClothEdge.Cuff, ref best, ref edge);
            // And none of the arm itself.
            Take((0.6f - share) * 0.2f, ClothEdge.Cuff, ref best, ref edge);
            return;
        }
        if (share <= 0.2f) return;
        float along = body.Along(arm, p.At, out float whole);
        Take(part.Sleeve * whole - along * Math.Clamp((share - 0.2f) / 0.4f, 0f, 1f), ClothEdge.Cuff, ref best, ref edge);
    }

    private static void Take(float inside, ClothEdge at, ref float best, ref ClothEdge edge)
    {
        if (inside < best) (best, edge) = (inside, at);
    }

    /// <summary>If the part is over a place on the skin, or hangs in front of it.</summary>
    public bool Protects(in SkinPoint p)
    {
        switch (part.Kind)
        {
            case SoftKind.Helmet: return p.Head > 0.5f && new ClothHelmet(body, part, 0f).Inside(p.At) >= 0f;
            case SoftKind.Panel: return ClothPanel.Covers(body, part, p);
            case SoftKind.Mask: return ClothMask.Covers(body, part, p);
            case SoftKind.Shoe: return ClothShoe.Covers(body, part, p);
            case SoftKind.Collar: return ClothCollar.Covers(body, part, p);
            case SoftKind.Cape: return ClothCape.Covers(body, part, p);
            case SoftKind.Bandolier: return ClothBandolier.Covers(body, part, p);
            case SoftKind.Crest or SoftKind.Band or SoftKind.Scabbard or SoftKind.Holster: return false;
        }
        if (Inside(p, out var edge) >= 0f) return true;
        return edge == ClothEdge.Hem && part.Kind != SoftKind.Coif && p.Arm < 0.5f && p.At.Y >= End && p.At.Y < Bottom;
    }

    /// <summary>How far the cloth is flared out at a height or along a sleeve.</summary>
    public Vector3 Flare(Limb limb, Vector3 at)
    {
        float wide = 0f, far = 0f;
        switch (limb)
        {
            case Limb.LeftArm or Limb.RightArm when part.Kind is SoftKind.Shirt or SoftKind.Suit:
                float along = body.Along(limb, at, out float whole);
                (wide, far) = (part.SleeveFlare, Share(part.FlareFrom * whole * part.Sleeve, whole * part.Sleeve, along));
                break;
            case Limb.LeftLeg or Limb.RightLeg when part.Kind is SoftKind.Pants or SoftKind.Suit:
                (wide, far) = (part.Flare, Share(-float.Lerp(body.Crotch, End, part.FlareFrom), -End, -at.Y));
                break;
            case Limb.Torso or Limb.LeftLeg or Limb.RightLeg when part.Kind == SoftKind.Shirt:
                (wide, far) = (part.TailFlare, Share(-body.Waist, -End, -at.Y));
                limb = Limb.Torso;
                break;
            case not Limb.Head when part.Kind == SoftKind.Coif:
                (wide, far) = (part.MantleFlare, Share(-body.NeckBase, -End, -at.Y));
                limb = Limb.Torso;
                break;
        }
        if (wide == 0f || far <= 0f) return Vector3.Zero;
        var away = (at - body.Axis(limb, at.Y)) with { Y = 0f };
        return away.LengthSquared() < 1e-8f ? Vector3.Zero : Vector3.Normalize(away) * wide * MathF.Pow(far, 1.4f);
    }

    private static float Share(float from, float to, float at) => to - from > 1e-4f ? Math.Clamp((at - from) / (to - from), 0f, 1f) : 0f;
}
