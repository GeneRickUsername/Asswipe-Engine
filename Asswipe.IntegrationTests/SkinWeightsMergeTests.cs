using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Buffers;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>
/// A skinned model with several meshes (body + eyes) is merged into one vertex buffer; each mesh's bone influences are
/// written at its vertex offset into one shared palette. Checked headless on the weight packing the loader uses.
/// </summary>
[Trait("Category", "Integration")]
public sealed class SkinWeightsMergeTests
{
    [Fact]
    public void Influences_of_a_second_mesh_land_at_its_vertex_offset()
    {
        // Mesh A: 3 vertices on bone 0. Mesh B (eyes): 2 vertices, rigid on bone 1, starting at vertex 3.
        var weights = new SkinWeights(5, 2);
        for (uint v = 0; v < 3; v++) weights.Add(v, 0, 1f);
        for (uint v = 0; v < 2; v++) weights.Add(3 + v, 1, 1f);

        var vertices = new Vertex[5];
        int unweighted = weights.WriteTo(vertices);

        Assert.Equal(0, unweighted);
        Assert.Equal(0, weights.RejectedInfluences);
        for (int v = 0; v < 3; v++) { Assert.Equal(0u, vertices[v].BoneIndices.X); Assert.Equal(1f, vertices[v].BoneWeights.X); }
        for (int v = 3; v < 5; v++) { Assert.Equal(1u, vertices[v].BoneIndices.X); Assert.Equal(1f, vertices[v].BoneWeights.X); }
    }

    [Fact]
    public void Influence_past_the_merged_vertex_count_is_rejected()
    {
        var weights = new SkinWeights(2, 1);
        weights.Add(2, 0, 1f);
        Assert.Equal(1, weights.RejectedInfluences);
    }
}
