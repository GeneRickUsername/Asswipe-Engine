using System.Numerics;

namespace Asswipe.Client.Extensions;

public static class BoneTextureUploader
{
    private const int TextureWidth = 1024; // Must match BoneTextureSize in GBufferRenderPass

    /// <summary>
    /// Writes a list of final skinning matrices for an entity into a Vector4 RGBA32F buffer.
    /// </summary>
    /// <param name="pixelBuffer">Destination array formatted as RGBA32F (Vector4 per texel).</param>
    /// <param name="startingTexelOffset">The allocated texel index offset for this mesh instance.</param>
    /// <param name="finalBoneMatrices">The computed model-space bone matrices.</param>
    public static void PackBoneMatrices(
        Span<Vector4> pixelBuffer,
        uint startingTexelOffset,
        ReadOnlySpan<Matrix4x4> finalBoneMatrices)
    {
        int texelIndex = (int)startingTexelOffset;

        for (int b = 0; b < finalBoneMatrices.Length; b++)
        {
            Matrix4x4 mat = finalBoneMatrices[b];

            // Transpose if matrix is Row-Major in C# so standard GLSL col-major works,
            // or write rows directly depending on your shader setup:
            pixelBuffer[texelIndex + 0] = new Vector4(mat.M11, mat.M12, mat.M13, mat.M14);
            pixelBuffer[texelIndex + 1] = new Vector4(mat.M21, mat.M22, mat.M23, mat.M24);
            pixelBuffer[texelIndex + 2] = new Vector4(mat.M31, mat.M32, mat.M33, mat.M34);
            pixelBuffer[texelIndex + 3] = new Vector4(mat.M41, mat.M42, mat.M43, mat.M44);

            texelIndex += 4;
        }
    }

    /// <summary>
    /// Converts a linear texel index to 2D (X, Y) pixel coordinates for GLSL texelFetch.
    /// </summary>
    public static (int X, int Y) TexelIndexTo2D(uint texelIndex)
    {
        int x = (int)(texelIndex % TextureWidth);
        int y = (int)(texelIndex / TextureWidth);
        return (x, y);
    }
}
