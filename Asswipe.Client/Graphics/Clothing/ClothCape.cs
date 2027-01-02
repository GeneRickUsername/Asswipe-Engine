using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>
/// Builds a draped cape or cloak: anchored round the neck/shoulders over whatever is worn beneath, flowing over the shoulder ridge
/// and hanging freely down the back with gentle pleated folds, flare, and bottom-weighted wind/motion billow.
/// </summary>
public static class ClothCape
{
    private const int Around = 32;
    private const int ShoulderRows = 5;

    public static bool Covers(ClothBody body, SoftPart part, in SkinPoint p)
    {
        if (p.Arm > 0.5f || p.Head > 0.5f) return false;
        float top = body.NeckBase + 0.02f;
        float bottom = top - part.CapeLength;
        if (p.At.Y > top || p.At.Y < bottom) return false;
        var away = p.At - body.Middle;
        float angleFromBack = MathF.Abs(MathF.Atan2(away.X, -away.Z)) * 180f / MathF.PI;
        return angleFromBack <= part.CapeWrap;
    }

    public static MeshData Build(ClothBody body, SoftPart part, ClothSurface under)
    {
        var sheet = new ClothSheet(body, part);
        float neckY = body.NeckBase + 0.01f;
        var neckSlice = ClothBelt.Slice(body, neckY + 0.02f);
        var hull = ClothBelt.Hull(neckSlice.Select(p => new Vector2(p.At.X, p.At.Z)).ToList());
        var neckMid = hull.Count >= 3
            ? new Vector2(hull.Average(p => p.X), hull.Average(p => p.Y))
            : new Vector2(body.Middle.X, body.Middle.Z);

        float length = Math.Clamp(part.CapeLength, 0.2f, 1.8f);
        int hangRows = Math.Clamp((int)MathF.Ceiling(length / 0.055f), 8, 28);
        int totalRows = ShoulderRows + hangRows;
        float wrapRad = Math.Clamp(part.CapeWrap, 45f, 172f) * MathF.PI / 180f;
        float off = body.Fit.SkinGap + part.Loose + part.Thickness;
        float stiff = Math.Clamp(part.Stiff, 0f, 1f);

        Pull neckPull = body.Only(body.Fit.Neck);
        Pull spinePull = body.Only(body.Fit.Spine);
        Pull hipsPull = body.Only(body.Fit.Hips);

        // Measure shoulder drape height & deltoid spheres so the cape flows cleanly OVER the shoulders without arm poke-through!
        float shoulderDrop = 0.16f;
        Vector3 leftShoulder = body.Joints[Limb.LeftArm][0];
        Vector3 rightShoulder = body.Joints[Limb.RightArm][0];
        const float deltoidRadius = 0.088f;
        var made = new int[Around + 1, totalRows + 1];

        for (int s = 0; s <= Around; s++)
        {
            float u = s / (float)Around; // 0 = right edge, 0.5 = center back, 1 = left edge
            float edgeT = MathF.Abs(u * 2f - 1f);
            float localLen = length * (1f - 0.08f * edgeT * edgeT);
            float pleatWave = MathF.Sin((u - 0.5f) * MathF.PI * 7f);

            // At the neck collar (r=0) wrap closer toward the sternum clasp (+22 deg), then open gracefully to CapeWrap down the chest!
            float collarWrapRad = MathF.Min(166f * MathF.PI / 180f, wrapRad + 22f * MathF.PI / 180f);
            float startTurn = MathF.PI - collarWrapRad + u * (collarWrapRad * 2f);
            var startWayXZ = new Vector2(MathF.Sin(startTurn), MathF.Cos(startTurn));
            float startBaseR = (hull.Count >= 3 ? ClothCollar.Reach(hull, neckMid, startWayXZ) : 0.075f) + off;

            Vector3 prevAt = new(neckMid.X + startWayXZ.X * startBaseR, neckY, neckMid.Y + startWayXZ.Y * startBaseR);
            float curRadius = startBaseR;

            for (int r = 0; r <= totalRows; r++)
            {
                float rowWrapRad = r <= ShoulderRows
                    ? float.Lerp(collarWrapRad, wrapRad, MathF.Pow(r / (float)ShoulderRows, 0.85f))
                    : wrapRad;
                // turn = PI is straight behind (-Z); sweep +/- rowWrapRad around the back toward the collarbone
                float turn = MathF.PI - rowWrapRad + u * (rowWrapRad * 2f);
                var wayXZ = new Vector2(MathF.Sin(turn), MathF.Cos(turn));
                var way3 = new Vector3(wayXZ.X, 0f, wayXZ.Y);
                float baseRadius = (hull.Count >= 3 ? ClothCollar.Reach(hull, neckMid, wayXZ) : 0.075f) + off;

                Vector3 at;
                Pull pull;
                float free;

                if (r <= ShoulderRows)
                {
                    // Drape smoothly outward from the neck collar over the trapezius & shoulder tops!
                    float st = r / (float)ShoulderRows;
                    float shoulderSpan = float.Lerp(0.15f, 0.25f, MathF.Sin(edgeT * MathF.PI * 0.5f));
                    float rad = baseRadius + shoulderSpan * st;
                    float targetY = neckY - shoulderDrop * st * st;
                    Vector3 probe = new(neckMid.X + wayXZ.X * rad, neckY + 0.22f, neckMid.Y + wayXZ.Y * rad);

                    if (under.Cast(probe, -Vector3.UnitY, 0.55f, null, out var onTop, out _, false))
                    {
                        float minY = onTop.At.Y + off + 0.006f;
                        targetY = MathF.Max(targetY, minY);
                        pull = Pull.Between(neckPull, onTop.Pull, st * 0.85f);
                    }
                    else
                    {
                        pull = Pull.Between(neckPull, spinePull, st);
                    }

                    at = new Vector3(neckMid.X + wayXZ.X * rad, targetY, neckMid.Y + wayXZ.Y * rad);
                    // Push cleanly over both torso AND upper-arm deltoid balls (arm: LeftArm / RightArm)!
                    foreach (Limb? limbCheck in new Limb?[] { null, Limb.LeftArm, Limb.RightArm })
                    {
                        if (under.Cast(new Vector3(neckMid.X, at.Y, neckMid.Y) + way3 * 0.58f, -way3, 0.58f, limbCheck, out var onSide, out _, false))
                        {
                            float minRad = Vector2.Dot(new Vector2(onSide.At.X - neckMid.X, onSide.At.Z - neckMid.Y), wayXZ) + off + 0.010f;
                            if (rad < minRad)
                            {
                                rad = minRad;
                                at.X = neckMid.X + wayXZ.X * rad;
                                at.Z = neckMid.Y + wayXZ.Y * rad;
                            }
                        }
                    }
                    PushOutsideSphere(ref at, leftShoulder, deltoidRadius + off, way3);
                    PushOutsideSphere(ref at, rightShoulder, deltoidRadius + off, way3);

                    curRadius = MathF.Max(curRadius, Vector2.Dot(new Vector2(at.X - neckMid.X, at.Z - neckMid.Y), wayXZ));
                    free = (0.04f + 0.10f * st * st) * (1f - stiff);
                    prevAt = at;
                }
                else
                {
                    // Free-hanging back cloak descending below the shoulders with flare, backward sweep & gentle vertical pleats!
                    float ht = (r - ShoulderRows) / (float)hangRows; // 0..1 from shoulder crest to hem
                    float y = prevAt.Y - localLen * ht;

                    // Natural bell flare + backward sweep so it clears the lower back, belt, scabbard, and calves cleanly
                    float flare = part.CapeFlare * MathF.Pow(ht, 1.35f);
                    float sweepBack = part.CapeSweep * MathF.Pow(ht, 1.25f) * (0.45f + 0.55f * (1f - edgeT));
                    float pleat = part.CapeDrape * pleatWave * MathF.Pow(ht, 0.9f);
                    float rad = curRadius + flare + pleat;

                    at = new Vector3(
                        neckMid.X + wayXZ.X * rad,
                        y,
                        neckMid.Y + wayXZ.Y * rad - sweepBack);

                    // Push gently outward if torso, arms (near upper back), belt, or hips protrude past the hanging sheet
                    foreach (Limb? limbCheck in ht < 0.45f ? new Limb?[] { null, Limb.LeftArm, Limb.RightArm } : new Limb?[] { null })
                    {
                        if (under.Cast(new Vector3(neckMid.X, y, neckMid.Y) + way3 * 0.72f, -way3, 0.72f, limbCheck, out var onBody, out _, false))
                        {
                            float bodyR = Vector2.Dot(new Vector2(onBody.At.X - neckMid.X, onBody.At.Z - neckMid.Y), wayXZ) + off + 0.012f;
                            float curR = Vector2.Dot(new Vector2(at.X - neckMid.X, at.Z - neckMid.Y), wayXZ);
                            if (curR < bodyR)
                            {
                                float push = bodyR - curR;
                                at.X += wayXZ.X * push;
                                at.Z += wayXZ.Y * push;
                            }
                        }
                    }
                    if (ht < 0.25f)
                    {
                        PushOutsideSphere(ref at, leftShoulder, deltoidRadius + off, way3);
                        PushOutsideSphere(ref at, rightShoulder, deltoidRadius + off, way3);
                    }

                    // Upper cape follows spine/chest; lower cape blends smoothly to hips so walking/turning swings it cleanly!
                    pull = Pull.Between(spinePull, hipsPull, Math.Clamp(ht * 1.15f, 0f, 1f));
                    // Strong bottom-weighted wind/motion flutter in gbuffer.vert (pinned at shoulders, billowy at hem!)
                    free = Math.Clamp(0.14f + 0.86f * MathF.Pow(ht, 1.35f), 0f, 1f) * (1f - stiff);
                }

                var skin = new SkinPoint(at, Vector3.Normalize(way3 + new Vector3(0f, r <= ShoulderRows ? 0.4f : 0.05f, 0f)), pull, 0f, 0f, 0f, 0f, 0f);
                made[s, r] = sheet.Add(at, skin, free);
            }
        }

        // Outward-facing CCW quads: (s,r) -> (s,r+1) -> (s+1,r+1) -> (s+1,r)
        for (int s = 0; s < Around; s++)
            for (int r = 0; r < totalRows; r++)
                sheet.Quad(made[s, r], made[s, r + 1], made[s + 1, r + 1], made[s + 1, r]);

        sheet.Close(inside: true);
        return sheet.Done();
    }

    private static void PushOutsideSphere(ref Vector3 at, Vector3 center, float radius, Vector3 fallbackOut)
    {
        Vector3 d = at - center;
        float lenSq = d.LengthSquared();
        if (lenSq >= radius * radius) return;
        Vector3 dir = lenSq > 1e-6f ? d / MathF.Sqrt(lenSq) : fallbackOut;
        // Bias upward slightly over the top of the shoulder so cloth rides smoothly over the deltoid crest
        if (dir.Y > -0.15f) dir = Vector3.Normalize(dir + new Vector3(0f, 0.25f, 0f));
        at = center + dir * radius;
    }
}
