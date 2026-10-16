using System.Numerics;

namespace Asswipe.Client.Extensions;

public static class HeightmapSampler
{
    /// <summary>
    /// Maps a unit sphere position (x, y, z) to equirectangular UV coordinates [0, 1].
    /// </summary>
    public static Vector2 SphereToEquirectangularUV(Vector3 dir)
    {
        // Vector3.Normalize ensures unit length
        Vector3 n = Vector3.Normalize(dir);

        float theta = MathF.Atan2(n.Z, n.X); // [-PI, PI]
        float phi = MathF.Asin(MathClamp(n.Y, -1.0f, 1.0f)); // [-PI/2, PI/2]

        float u = (theta + MathF.PI) / (2.0f * MathF.PI);
        float v = (phi + (MathF.PI * 0.5f)) / MathF.PI;

        return new Vector2(u, v);
    }

    /// <summary>
    /// Samples a height value from RGBA float pixel data using bilinear interpolation.
    /// </summary>
    public static float SampleBilinearRChannel(float[] pixelData, uint width, uint height, Vector2 uv)
    {
        float u = MathClamp(uv.X, 0.0f, 1.0f) * (width - 1);
        float v = MathClamp(uv.Y, 0.0f, 1.0f) * (height - 1);

        int x0 = (int)MathF.Floor(u);
        int y0 = (int)MathF.Floor(v);
        int x1 = Math.Min(x0 + 1, (int)width - 1);
        int y1 = Math.Min(y0 + 1, (int)height - 1);

        float tx = u - x0;
        float ty = v - y0;

        // Assumes RGBA (4 floats per pixel), R channel is stored at offset 0
        float h00 = pixelData[(y0 * width + x0) * 4];
        float h10 = pixelData[(y0 * width + x1) * 4];
        float h01 = pixelData[(y1 * width + x0) * 4];
        float h11 = pixelData[(y1 * width + x1) * 4];

        float h0 = h00 + tx * (h10 - h00);
        float h1 = h01 + tx * (h11 - h01);
        return h0 + ty * (h1 - h0); // Lerp column
    }

    private static float MathClamp(float val, float min, float max) => Math.Max(min, Math.Min(max, val));
}
