using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>
/// Builds a continuous 3D diagonal cross-body strap (bandolier, baldric, sash, or rifle sling) wrapping smoothly
/// from one shoulder, diagonally across the chest, around the opposite hip, and back up across the shoulder blades.
/// Supports single-diagonal (left or right) and double-X cross bandoliers, plus evenly spaced cartridge loops / pouches!
/// </summary>
public static class ClothBandolier
{
    private const int Steps = 64;
    private const int Across = 4;

    public static bool Covers(ClothBody body, SoftPart part, in SkinPoint p)
    {
        if (p.Arm > 0.5f || p.Head > 0.5f) return false;
        float low = body.Waist + part.Drop - part.Width;
        float high = body.NeckBase + 0.06f;
        return p.At.Y >= low && p.At.Y <= high;
    }

    public static MeshData Build(ClothBody body, SoftPart part, ClothSurface under)
    {
        var sheet = new ClothSheet(body, part);
        float side = part.StrapSide;
        if (MathF.Abs(side) < 0.25f)
        {
            // Double X-cross bandolier!
            BuildLoop(body, part, under, sheet, +1f, extraLift: 0f);
            BuildLoop(body, part, under, sheet, -1f, extraLift: part.Thickness + 0.003f);
        }
        else
        {
            BuildLoop(body, part, under, sheet, side >= 0f ? 1f : -1f, extraLift: 0f);
        }
        return sheet.Done();
    }

    private static void BuildLoop(ClothBody body, SoftPart part, ClothSurface under, ClothSheet sheet, float sideSign, float extraLift)
    {
        Vector3 mid = body.Middle;
        Vector3 shJoint = sideSign > 0f ? body.Joints[Limb.LeftArm][0] : body.Joints[Limb.RightArm][0];
        // Shoulder crest sits slightly inward from the deltoid ball so the strap rides naturally over the collarbone/trapezius
        float shX = float.Lerp(mid.X, shJoint.X, 0.58f);
        float shY = body.NeckBase + 0.025f;
        float hipY = body.Waist + part.Drop;
        float midY = (shY + hipY) * 0.5f;
        float halfY = MathF.Max(0.12f, (shY - hipY) * 0.5f);
        float halfW = Math.Clamp(part.Width, 0.015f, 0.16f) * 0.5f;
        float off = body.Fit.SkinGap + part.Loose + part.Thickness + extraLift;

        // Sample a smooth closed path around the torso:
        // t = 0.00: top of shoulder (shX, shY, mid.Z)
        // t = 0.25: front center chest (mid.X, midY, +Z)
        // t = 0.50: opposite hip (-sideSign, hipY, mid.Z)
        // t = 0.75: center back (mid.X, midY, -Z)
        var centers = new Vector3[Steps];
        var outDirs = new Vector3[Steps];
        var skins = new SkinPoint[Steps];
        var frees = new float[Steps];

        Pull spinePull = body.Only(body.Fit.Spine);

        for (int i = 0; i < Steps; i++)
        {
            float t = i / (float)Steps;
            float angle = t * MathF.Tau; // 0 = shoulder top, PI/2 = front chest, PI = opp hip, 3PI/2 = back
            float cosA = MathF.Cos(angle);
            float sinA = MathF.Sin(angle);

            float y = midY + halfY * cosA;
            // Smooth radial cast direction around the torso in the diagonal plane
            // At angle=0 (shoulder): cast downward onto shoulder top; at angle=PI/2 (front): cast from +Z; at PI (hip): from opposite X; at 3PI/2 (back): from -Z
            Vector3 castOut;
            Vector3 anchor;
            if (cosA > 0.72f)
            {
                // Top of shoulder crest: blend smoothly from radial to upward cast
                float topT = Math.Clamp((cosA - 0.72f) / 0.28f, 0f, 1f);
                topT = topT * topT * (3f - 2f * topT);
                Vector3 horiz = Vector3.Normalize(new Vector3(sideSign * 0.55f, 0f, sinA));
                castOut = Vector3.Normalize(Vector3.Lerp(horiz, Vector3.Normalize(new Vector3(sideSign * 0.12f, 1f, sinA * 0.35f)), topT));
                anchor = new Vector3(float.Lerp(mid.X, shX, MathF.Max(0f, cosA)), y, mid.Z);
            }
            else
            {
                // Smooth diagonal azimuth: x sweeps from +sideSign (shoulder) -> 0 (chest) -> -sideSign (hip) -> 0 (back)
                float horizX = sideSign * cosA * 1.05f;
                float horizZ = sinA;
                castOut = Vector3.Normalize(new Vector3(horizX, 0f, horizZ));
                anchor = new Vector3(mid.X, y, mid.Z);
            }

            if (under.Cast(anchor + castOut * 0.65f, -castOut, 0.75f, null, out var on, out float free, head: false))
            {
                centers[i] = on.At + castOut * off;
                outDirs[i] = Vector3.Normalize(Vector3.Lerp(castOut, on.Out.LengthSquared() > 1e-4f ? Vector3.Normalize(on.Out) : castOut, 0.45f));
                skins[i] = on;
                frees[i] = free * 0.35f; // bandolier sits snug against the body/coat
            }
            else
            {
                centers[i] = anchor + castOut * (0.14f + off);
                outDirs[i] = castOut;
                skins[i] = new SkinPoint(centers[i], castOut, spinePull, 0f, 0f, 0f, 0f, 0f);
                frees[i] = 0f;
            }
        }

        // Smooth center curve slightly (3 Laplacian passes, keeping outward clearance!) so the leather strap flows cleanly across chest hollows
        for (int pass = 0; pass < 3; pass++)
        {
            var next = new Vector3[Steps];
            for (int i = 0; i < Steps; i++)
            {
                Vector3 avg = (centers[(i + Steps - 1) % Steps] + centers[i] * 2f + centers[(i + 1) % Steps]) * 0.25f;
                float pushIn = Vector3.Dot(centers[i] - avg, outDirs[i]);
                if (pushIn > 0f) avg += outDirs[i] * pushIn; // never pull inward into the body!
                next[i] = avg;
            }
            centers = next;
        }

        // Extrude strap cross-section along the closed loop
        var ring = new int[Steps, Across + 1];
        var tangents = new Vector3[Steps];
        var sideVecs = new Vector3[Steps];
        for (int i = 0; i < Steps; i++)
        {
            Vector3 prev = centers[(i + Steps - 1) % Steps];
            Vector3 next = centers[(i + 1) % Steps];
            Vector3 tang = next - prev;
            tang = tang.LengthSquared() > 1e-6f ? Vector3.Normalize(tang) : Vector3.UnitY;
            Vector3 sideV = Vector3.Cross(outDirs[i], tang);
            sideV = sideV.LengthSquared() > 1e-6f ? Vector3.Normalize(sideV) : Vector3.UnitX;
            tangents[i] = tang;
            sideVecs[i] = sideV;

            for (int a = 0; a <= Across; a++)
            {
                float sFrac = a / (float)Across * 2f - 1f; // -1..+1 across strap width
                float crown = (1f - sFrac * sFrac) * 0.0025f; // subtle convex leather strap profile
                Vector3 pos = centers[i] + sideV * (sFrac * halfW) + outDirs[i] * crown;
                // Re-project edge vertices gently onto underlying surface so wide straps never clip at edges
                if (MathF.Abs(sFrac) > 0.4f && under.Cast(pos + outDirs[i] * 0.15f, -outDirs[i], 0.22f, null, out var edgeOn, out _, head: false))
                {
                    float minAlong = Vector3.Dot(edgeOn.At - pos, outDirs[i]) + off * 0.85f;
                    if (minAlong > 0f) pos += outDirs[i] * minAlong;
                }
                ring[i, a] = sheet.Add(pos, skins[i], frees[i]);
            }
        }

        for (int i = 0; i < Steps; i++)
        {
            int next = (i + 1) % Steps;
            for (int a = 0; a < Across; a++)
            {
                // Outward winding: (tang x sideV) = +outDirs when quad is (i,a) -> (next,a) -> (next,a+1) -> (i,a+1)
                sheet.Quad(ring[i, a], ring[next, a], ring[next, a + 1], ring[i, a + 1]);
            }
        }
        // Check winding against outDirs[0] and flip if reversed
        if (sheet.Triangles.Count > 0)
        {
            var (ta, tb, tc) = sheet.Triangles[0];
            var n0 = Vector3.Cross(sheet.At[tb] - sheet.At[ta], sheet.At[tc] - sheet.At[ta]);
            if (Vector3.Dot(n0, outDirs[0]) < 0f)
                for (int k = 0; k < sheet.Triangles.Count; k++)
                    sheet.Triangles[k] = (sheet.Triangles[k].A, sheet.Triangles[k].C, sheet.Triangles[k].B);
        }
        sheet.Close(inside: true);

        // 2. Evenly spaced cartridge loops / ammo pouches along the front chest diagonal!
        int loopCount = Math.Clamp((int)MathF.Round(part.Loops), 0, 24);
        if (loopCount > 0 && part.LoopBulge > 0.002f)
        {
            float loopLen = Math.Clamp(part.LoopSize, 0.008f, 0.065f);
            float loopW = MathF.Min(halfW * 1.65f, MathF.Max(loopLen * 1.35f, halfW * 1.25f));
            float bulge = Math.Clamp(part.LoopBulge, 0.004f, 0.045f);
            // Front chest diagonal spans t in [0.09 .. 0.42]
            for (int l = 0; l < loopCount; l++)
            {
                float frac = loopCount == 1 ? 0.5f : l / (float)(loopCount - 1);
                float tPos = float.Lerp(0.09f, 0.41f, frac) * Steps;
                int idx0 = ((int)MathF.Floor(tPos)) % Steps;
                int idx1 = (idx0 + 1) % Steps;
                float ft = tPos - MathF.Floor(tPos);

                Vector3 c = Vector3.Lerp(centers[idx0], centers[idx1], ft);
                Vector3 nOut = Vector3.Normalize(Vector3.Lerp(outDirs[idx0], outDirs[idx1], ft));
                Vector3 tang = Vector3.Normalize(Vector3.Lerp(tangents[idx0], tangents[idx1], ft));
                Vector3 sideV = Vector3.Normalize(Vector3.Cross(nOut, tang));
                var skin = skins[idx0];
                float free = frees[idx0];

                AddPouchLoop(sheet, c, nOut, tang, sideV, loopLen * 0.5f, loopW * 0.5f, bulge, part.Thickness, skin, free);
            }
        }
    }

    /// <summary>Adds one rounded cylindrical cartridge loop / leather ammo pouch protruding cleanly off the strap.</summary>
    private static void AddPouchLoop(
        ClothSheet sheet,
        Vector3 center,
        Vector3 nOut,
        Vector3 tang,
        Vector3 sideV,
        float halfAlong,
        float halfAcross,
        float bulge,
        float thickness,
        in SkinPoint skin,
        float free)
    {
        const int segU = 6; // along strap (rounded cylinder arch)
        const int segV = 4; // across strap width
        var grid = new int[segU + 1, segV + 1];
        for (int u = 0; u <= segU; u++)
        {
            float su = u / (float)segU * 2f - 1f; // -1..+1
            float arch = MathF.Sqrt(MathF.Max(0f, 1f - su * su * 0.92f));
            for (int v = 0; v <= segV; v++)
            {
                float sv = v / (float)segV * 2f - 1f;
                float edgeSoft = 1f - 0.22f * sv * sv * sv * sv;
                Vector3 p = center
                    + tang * (su * halfAlong)
                    + sideV * (sv * halfAcross)
                    + nOut * (thickness + bulge * arch * edgeSoft);
                grid[u, v] = sheet.Add(p, skin, free);
            }
        }
        for (int u = 0; u < segU; u++)
            for (int v = 0; v < segV; v++)
                sheet.Quad(grid[u, v], grid[u + 1, v], grid[u + 1, v + 1], grid[u, v + 1]);

        if (sheet.Triangles.Count > 0)
        {
            var (ta, tb, tc) = sheet.Triangles[0];
            var n0 = Vector3.Cross(sheet.At[tb] - sheet.At[ta], sheet.At[tc] - sheet.At[ta]);
            if (Vector3.Dot(n0, nOut) < 0f)
                for (int k = 0; k < sheet.Triangles.Count; k++)
                    sheet.Triangles[k] = (sheet.Triangles[k].A, sheet.Triangles[k].C, sheet.Triangles[k].B);
        }
        sheet.Close(inside: false, _ => bulge + thickness, down: -nOut);
    }
}
