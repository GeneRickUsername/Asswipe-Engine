using System.Numerics;
using Asswipe.Client.Graphics.Buffers;

namespace Asswipe.Client.Graphics.Weapons;

/// <summary>
/// Procedurally generates magnification-scaled 3D etched ballistic/mil-dot scope reticles (duplex crosshairs,
/// horizontal windage ticks, and vertical BDC distance drop stadia) positioned inside the scope's ocular plane.
/// </summary>
public static class ScopeReticleMeshGenerator
{
    /// <summary>
    /// Computes the physical spacing (m) between adjacent 1-mil / 100 m distance ticks on the reticle plane for a
    /// given <paramref name="magnification"/> and <paramref name="focalLengthM"/>.
    /// </summary>
    public static float TickSpacingMeters(float tubeRadiusM, float magnification, float focalLengthM)
    {
        float mag = MathF.Max(1f, magnification);
        float focal = MathF.Max(0.02f, focalLengthM);
        // Physical angular mil spacing scaled by magnification so higher-zoom scopes spread BDC ticks across the FOV.
        float raw = 0.001f * focal * mag * 5.0f;
        return Math.Clamp(raw, tubeRadiusM * 0.075f, tubeRadiusM * 0.24f);
    }

    /// <summary>
    /// Builds a double-sided thin dark etched reticle mesh in the scope's local frame (facing -Z toward the shooter's
    /// eye) centered at <paramref name="localCenter"/>.
    /// </summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildReticle(
        float tubeRadiusM,
        float magnification,
        float focalLengthM,
        Vector3 localCenter,
        Vector4? color = null)
    {
        float r = MathF.Max(0.005f, tubeRadiusM * 0.92f);
        float tickStep = TickSpacingMeters(tubeRadiusM, magnification, focalLengthM);
        float fineHalfW = MathF.Max(0.00014f, r * 0.011f);
        float postHalfW = fineHalfW * 3.0f;
        float postStart = r * 0.62f;
        Vector4 c = color ?? new Vector4(0.03f, 0.03f, 0.03f, 1f);
        Vector2 uv1 = new(0.25f, 0.1f);

        var verts = new List<Vertex>(256);
        var indices = new List<uint>(384);

        void AddBar(float x0, float y0, float x1, float y1)
        {
            uint baseIdx = (uint)verts.Count;
            var nrm = -Vector3.UnitZ;
            verts.Add(new Vertex { Position = localCenter + new Vector3(x0, y0, 0f), Normal = nrm, UV0 = new(0f, 0f), Color = c, UV1 = uv1, UV2 = Vector2.Zero });
            verts.Add(new Vertex { Position = localCenter + new Vector3(x1, y0, 0f), Normal = nrm, UV0 = new(1f, 0f), Color = c, UV1 = uv1, UV2 = Vector2.Zero });
            verts.Add(new Vertex { Position = localCenter + new Vector3(x1, y1, 0f), Normal = nrm, UV0 = new(1f, 1f), Color = c, UV1 = uv1, UV2 = Vector2.Zero });
            verts.Add(new Vertex { Position = localCenter + new Vector3(x0, y1, 0f), Normal = nrm, UV0 = new(0f, 1f), Color = c, UV1 = uv1, UV2 = Vector2.Zero });
            // Front (-Z) and back (+Z) faces so it is visible regardless of winding/cull
            indices.Add(baseIdx); indices.Add(baseIdx + 1); indices.Add(baseIdx + 2);
            indices.Add(baseIdx); indices.Add(baseIdx + 2); indices.Add(baseIdx + 3);
            indices.Add(baseIdx); indices.Add(baseIdx + 2); indices.Add(baseIdx + 1);
            indices.Add(baseIdx); indices.Add(baseIdx + 3); indices.Add(baseIdx + 2);
        }

        // Fine full-span horizontal & vertical hairlines
        AddBar(-r, -fineHalfW, r, fineHalfW);
        AddBar(-fineHalfW, -r, fineHalfW, r);

        // Thick outer duplex posts (left, right, bottom) to draw the eye cleanly to center
        AddBar(-r, -postHalfW, -postStart, postHalfW);
        AddBar(postStart, -postHalfW, r, postHalfW);
        AddBar(-postHalfW, -r, postHalfW, -postStart);

        // Magnification-scaled BDC distance drop ticks along lower vertical stadia (-Y)
        int maxTicks = Math.Clamp((int)MathF.Floor((postStart - tickStep * 0.5f) / tickStep), 2, 8);
        for (int i = 1; i <= maxTicks; i++)
        {
            float y = -i * tickStep;
            // Wider stadia bar at even distance milestones (200m, 400m, 600m) for instant range estimation
            float halfLen = (i % 2 == 0) ? r * 0.14f : r * 0.075f;
            float halfH = fineHalfW * (i % 2 == 0 ? 1.25f : 1.0f);
            AddBar(-halfLen, y - halfH, halfLen, y + halfH);
        }

        // Upper rangefinding stadia ticks (+Y, half count)
        int upTicks = Math.Max(1, maxTicks / 2);
        for (int i = 1; i <= upTicks; i++)
        {
            float y = i * tickStep;
            float halfLen = r * 0.065f;
            AddBar(-halfLen, y - fineHalfW, halfLen, y + fineHalfW);
        }

        // Horizontal windage ticks (-X and +X)
        for (int i = 1; i <= maxTicks; i++)
        {
            float x = i * tickStep;
            float halfH = (i % 2 == 0) ? r * 0.10f : r * 0.055f;
            AddBar(x - fineHalfW, -halfH, x + fineHalfW, halfH);
            AddBar(-x - fineHalfW, -halfH, -x + fineHalfW, halfH);
        }

        return (verts.ToArray(), indices.ToArray());
    }
}
