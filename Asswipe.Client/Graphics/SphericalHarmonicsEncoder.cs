using System.Numerics;

using Asswipe.Shared.Graphics.Buffers;

namespace Asswipe.Client.Graphics;

public static class SphericalHarmonicsEncoder
{
    // Evaluates the 9 L2 real spherical harmonic basis functions for a normalized direction vector N
    public static void EvaluateL2Basis(Vector3 N, Span<float> Y)
    {
        // Band 0 (1 coefficient)
        Y[0] = 0.282095f;

        // Band 1 (3 coefficients)
        Y[1] = -0.488603f * N.Y;
        Y[2] = 0.488603f * N.Z;
        Y[3] = -0.488603f * N.X;

        // Band 2 (5 coefficients)
        Y[4] = 1.092548f * N.X * N.Y;
        Y[5] = -1.092548f * N.Y * N.Z;
        Y[6] = 0.315392f * (3.0f * N.Z * N.Z - 1.0f);
        Y[7] = -1.092548f * N.X * N.Z;
        Y[8] = 0.546274f * (N.X * N.X - N.Y * N.Y);
    }

    /// <summary>
    /// Encodes N incoming directional light samples into an L2 GpuLightProbeData structure.
    /// </summary>
    /// <param name="directions">Normalized directions where light sample rays originated.</param>
    /// <param name="radianceSamples">RGB color/intensity sampled from that direction.</param>
    /// <param name="probePosition">World position of the probe.</param>
    public static GpuLightProbeData EncodeProbe(Vector3[] directions, Vector3[] radianceSamples, Vector3 probePosition)
    {
        Span<Vector3> shCoeffs = stackalloc Vector3[9];
        shCoeffs.Clear();

        Span<float> Y = stackalloc float[9];
        int sampleCount = directions.Length;
        float weight = (4.0f * MathF.PI) / sampleCount; // Differential solid angle weight

        for (int i = 0; i < sampleCount; i++)
        {
            Vector3 dir = Vector3.Normalize(directions[i]);
            Vector3 radiance = radianceSamples[i];

            EvaluateL2Basis(dir, Y);

            for (int j = 0; j < 9; j++)
            {
                shCoeffs[j] += radiance * Y[j] * weight;
            }
        }

        // Pack into GpuLightProbeData struct for GPU upload
        return new GpuLightProbeData
        {
            Position = new Vector4(probePosition, 1.0f),
            L0_0 = new Vector4(shCoeffs[0], 0f),
            L1_m1 = new Vector4(shCoeffs[1], 0f),
            L1_0 = new Vector4(shCoeffs[2], 0f),
            L1_p1 = new Vector4(shCoeffs[3], 0f),
            L2_m2 = new Vector4(shCoeffs[4], 0f),
            L2_m1 = new Vector4(shCoeffs[5], 0f),
            L2_0 = new Vector4(shCoeffs[6], 0f),
            L2_p1 = new Vector4(shCoeffs[7], 0f),
            L2_p2 = new Vector4(shCoeffs[8], 0f)
        };
    }
}
