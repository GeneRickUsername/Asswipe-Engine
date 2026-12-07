using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Silk.NET.Maths;

namespace Asswipe.Client.Graphics;

/// <summary>
/// Gathers per-vertex bone influences from an imported mesh (Assimp stores them per bone, not per vertex) and packs
/// the strongest <see cref="MaxInfluences"/> into <see cref="Vertex.BoneIndices"/> / <see cref="Vertex.BoneWeights"/>,
/// normalised to sum to 1. Kept free of Vulkan/Assimp types so it can be checked headless.
/// </summary>
public sealed class SkinWeights
{
    public const int MaxInfluences = 4;

    private readonly uint[] _indices;
    private readonly float[] _weights;
    private readonly uint _boneCount;

    public int VertexCount { get; }

    /// <summary>Influences dropped because the vertex already had <see cref="MaxInfluences"/> stronger ones.</summary>
    public int DroppedInfluences { get; private set; }

    /// <summary>Influences rejected for a bad vertex id, bone index or weight (NaN, Inf, &lt;= 0).</summary>
    public int RejectedInfluences { get; private set; }

    public SkinWeights(int vertexCount, uint boneCount)
    {
        VertexCount = vertexCount;
        _boneCount = boneCount;
        _indices = new uint[vertexCount * MaxInfluences];
        _weights = new float[vertexCount * MaxInfluences];
    }

    /// <summary>Adds one bone influence, keeping only the strongest <see cref="MaxInfluences"/> per vertex.</summary>
    public void Add(uint vertexId, uint boneIndex, float weight)
    {
        if (vertexId >= (uint)VertexCount || boneIndex >= _boneCount || !float.IsFinite(weight) || weight <= 0f)
        {
            RejectedInfluences++;
            return;
        }

        int baseSlot = (int)vertexId * MaxInfluences;

        // Same bone listed twice for a vertex: merge.
        for (int i = 0; i < MaxInfluences; i++)
        {
            if (_weights[baseSlot + i] > 0f && _indices[baseSlot + i] == boneIndex)
            {
                _weights[baseSlot + i] += weight;
                return;
            }
        }

        // Replace the weakest slot if this influence is stronger.
        int weakest = 0;
        for (int i = 1; i < MaxInfluences; i++)
        {
            if (_weights[baseSlot + i] < _weights[baseSlot + weakest])
                weakest = i;
        }

        if (_weights[baseSlot + weakest] > 0f)
        {
            DroppedInfluences++;
            if (_weights[baseSlot + weakest] >= weight) return;
        }

        _indices[baseSlot + weakest] = boneIndex;
        _weights[baseSlot + weakest] = weight;
    }

    /// <summary>
    /// Writes normalised influences into <paramref name="vertices"/>. Vertices with no influence get all-zero weights,
    /// which the shader treats as "follow the mesh" (identity). Returns how many such vertices there were.
    /// </summary>
    public int WriteTo(Span<Vertex> vertices)
    {
        int unweighted = 0;
        int count = Math.Min(vertices.Length, VertexCount);

        for (int v = 0; v < count; v++)
        {
            int baseSlot = v * MaxInfluences;
            float sum = 0f;
            for (int i = 0; i < MaxInfluences; i++) sum += _weights[baseSlot + i];

            if (sum <= 1e-8f)
            {
                vertices[v].BoneIndices = default;
                vertices[v].BoneWeights = Vector4.Zero;
                unweighted++;
                continue;
            }

            float inv = 1f / sum;
            vertices[v].BoneIndices = new Vector4D<uint>(_indices[baseSlot], _indices[baseSlot + 1], _indices[baseSlot + 2], _indices[baseSlot + 3]);
            vertices[v].BoneWeights = new Vector4(_weights[baseSlot] * inv, _weights[baseSlot + 1] * inv, _weights[baseSlot + 2] * inv, _weights[baseSlot + 3] * inv);
        }

        return unweighted;
    }
}
