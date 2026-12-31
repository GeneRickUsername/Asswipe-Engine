using System.Numerics;
using Asswipe.Client.Graphics.Armor;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Weapons;
using Asswipe.Shared.Components.Weapons;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class GarmentTests
{
    [Fact]
    public void BuildFromWearerMesh_ExtractsOnlyTargetBoneTriangles_InflatesAlongWeldedNormals_AndPreservesSkinning()
    {
        // Build a tiny synthetic wearer mesh:
        // Triangle 0 (verts 0,1,2): weighted to bone 3 ("chest")
        // Triangle 1 (verts 3,4,5): weighted to bone 9 ("shin.L") — should be excluded
        // Also add a coincident UV seam vertex at (0,0,0) with slightly tilted normal to verify seam welding!
        var chestVerts = new Vertex[]
        {
            new() { Position = new(0f, 0f, 0f), Normal = Vector3.Normalize(new(0.2f, 0f, 1f)), UV0 = new(0f, 0f), BoneIndices = new Vector4D<uint>(3, 0, 0, 0), BoneWeights = new(1f, 0f, 0f, 0f) },
            new() { Position = new(1f, 0f, 0f), Normal = new(0f, 0f, 1f), UV0 = new(1f, 0f), BoneIndices = new Vector4D<uint>(3, 4, 0, 0), BoneWeights = new(0.7f, 0.3f, 0f, 0f) },
            new() { Position = new(0f, 1f, 0f), Normal = new(0f, 0f, 1f), UV0 = new(0f, 1f), BoneIndices = new Vector4D<uint>(3, 0, 0, 0), BoneWeights = new(1f, 0f, 0f, 0f) },
            // Leg triangle (excluded)
            new() { Position = new(0f, -1f, 0f), Normal = new(0f, 0f, 1f), UV0 = new(0f, 0f), BoneIndices = new Vector4D<uint>(9, 0, 0, 0), BoneWeights = new(1f, 0f, 0f, 0f) },
            new() { Position = new(1f, -1f, 0f), Normal = new(0f, 0f, 1f), UV0 = new(1f, 0f), BoneIndices = new Vector4D<uint>(9, 0, 0, 0), BoneWeights = new(1f, 0f, 0f, 0f) },
            new() { Position = new(0f, -2f, 0f), Normal = new(0f, 0f, 1f), UV0 = new(0f, 1f), BoneIndices = new Vector4D<uint>(9, 0, 0, 0), BoneWeights = new(1f, 0f, 0f, 0f) },
            // Seam duplicate of vert 0 at (0,0,0) with opposite X tilt -> welded normal should average to (0,0,1)
            new() { Position = new(0f, 0f, 0f), Normal = Vector3.Normalize(new(-0.2f, 0f, 1f)), UV0 = new(1f, 0f), BoneIndices = new Vector4D<uint>(3, 0, 0, 0), BoneWeights = new(1f, 0f, 0f, 0f) },
        };
        uint[] indices = [0, 1, 2, 3, 4, 5, 6, 2, 1];
        var targetBones = new HashSet<uint> { 3 };
        float inflation = 0.02f;
        var clothColor = new Vector4(0.3f, 0.4f, 0.25f, 1f);

        var (verts, outIdx) = GarmentMeshGenerator.BuildFromWearerMesh(chestVerts, indices, targetBones, inflation, clothColor, materialSlot: 1, materialSlots: 2);

        // Exactly the 2 chest triangles (6 indices), leg triangle excluded
        Assert.Equal(6, outIdx.Length);
        Assert.Equal(4, verts.Length);

        // Seam vertices (original 0 and 6) must inflate to the exact same position -> zero UV-seam crack!
        Assert.True(Vector3.Distance(verts[0].Position, verts[3].Position) < 1e-5f);
        Assert.InRange(verts[0].Position.Z, inflation - 1e-4f, inflation + 1e-4f);

        // Exact bone indices and weights preserved
        Assert.Equal(3u, verts[1].BoneIndices.X);
        Assert.Equal(4u, verts[1].BoneIndices.Y);
        Assert.Equal(0.7f, verts[1].BoneWeights.X, 4);
        Assert.Equal(0.3f, verts[1].BoneWeights.Y, 4);

        // Color, UV1 material slot, and UV2 detail scale populated
        Assert.Equal(clothColor, verts[0].Color);
        Assert.InRange(verts[0].UV1.X, 0.74f, 0.76f); // slot 1 of 2 -> 0.75
        Assert.True(verts[1].UV2.X > 1f);
    }

    [Fact]
    public void BuildStrapRibbon_And_SampleStrap_ProduceClosedLoopAndOrthonormalFrame()
    {
        var pts = new Vector3[]
        {
            new(-0.15f,  0.18f,  0.12f),
            new( 0.16f, -0.14f,  0.13f),
            new( 0.15f, -0.14f, -0.13f),
            new(-0.14f,  0.18f, -0.12f),
        };
        var (verts, indices) = GarmentMeshGenerator.BuildStrapRibbon(pts, Vector3.Zero, 0.06f, 0.009f, closedLoop: true, new Vector4(0.24f, 0.15f, 0.09f, 1f));

        Assert.NotEmpty(verts);
        Assert.NotEmpty(indices);
        Assert.Equal(0, indices.Length % 3);

        var f = GarmentMeshGenerator.SampleStrap(pts, Vector3.Zero, closedLoop: true, 0.35f);
        Assert.InRange(f.Tangent.Length(), 0.99f, 1.01f);
        Assert.InRange(f.Normal.Length(), 0.99f, 1.01f);
        Assert.InRange(f.Binormal.Length(), 0.99f, 1.01f);
        Assert.True(MathF.Abs(Vector3.Dot(f.Tangent, f.Normal)) < 1e-4f);
        Assert.True(MathF.Abs(Vector3.Dot(f.Normal, f.Binormal)) < 1e-4f);

        // Shrink-wrapped strap inherits exact bone weights from the wearer's body vertices!
        var bodyVerts = new Vertex[]
        {
            new() { Position = new(-0.14f, 0.16f, 0.11f), Normal = Vector3.Normalize(new(-1f, 0f, 1f)), BoneIndices = new Vector4D<uint>(5, 0, 0, 0), BoneWeights = new(1f, 0f, 0f, 0f) },
            new() { Position = new( 0.14f, -0.13f, 0.12f), Normal = Vector3.Normalize(new( 1f, 0f, 1f)), BoneIndices = new Vector4D<uint>(5, 0, 0, 0), BoneWeights = new(1f, 0f, 0f, 0f) },
        };
        var (wrappedVerts, wrappedIdx) = GarmentMeshGenerator.BuildStrapFromWearerMesh(bodyVerts, pts, Vector3.Zero, 0.05f, 0.008f, 0.006f, true, Vector4.One);
        Assert.NotEmpty(wrappedVerts);
        Assert.NotEmpty(wrappedIdx);
        Assert.All(wrappedVerts, v => Assert.Equal(5u, v.BoneIndices.X));
    }

    [Fact]
    public void ScopeReticle_ScalesDistanceTickSpacingWithMagnification_AndFitsChecksWeaponId()
    {
        float spacing2x = ScopeReticleMeshGenerator.TickSpacingMeters(0.0165f, 2.0f, 0.095f);
        float spacing4x = ScopeReticleMeshGenerator.TickSpacingMeters(0.0165f, 4.0f, 0.095f);
        Assert.True(spacing4x > spacing2x, $"4x tick spacing ({spacing4x}) should exceed 2x ({spacing2x}).");

        var (verts, indices) = ScopeReticleMeshGenerator.BuildReticle(0.0165f, 4.0f, 0.095f, new Vector3(0f, 0.032f, -0.078f));
        Assert.NotEmpty(verts);
        Assert.NotEmpty(indices);
        Assert.Equal(0, indices.Length % 3);

        var arScope = new WeaponAttachmentComponent { Kind = WeaponAttachmentKind.Optic, Socket = "Optic", CompatibleWeapons = ["M16"], Magnification = 4.0f };
        Assert.True(arScope.Fits("M16"));
        Assert.False(arScope.Fits("M1911"));
    }

    [Fact]
    public void DrawPhysics_CylindricalBlendAvoidsTorso_AndConstrainedBladeDrawPivotsScabbard()
    {
        // Cross-body sweep from left hip (+X) to right front (-X, +Z) must stay outside torso cylinder!
        var leftHip = new Vector3(0.24f, 0.95f, 0.02f);
        var rightFront = new Vector3(-0.24f, 1.15f, 0.22f);
        for (int i = 1; i < 10; i++)
        {
            float u = i / 10f;
            var p = Asswipe.Client.Systems.Hands.DrawPhysics.BlendAroundTorso(leftHip, rightFront, u, torsoRadius: 0.23f);
            float r = MathF.Sqrt(p.X * p.X + (p.Z - 0.015f) * (p.Z - 0.015f));
            Assert.True(r >= 0.229f, $"Mid-sweep radius {r} clipped inside torso at u={u}");
            Assert.True(p.Z > 0f, $"Cross-body sweep should pass in front (+Z), got Z={p.Z} at u={u}");
        }

        // Constrained blade draw: mid-draw scabbard pitch is nonzero, and start/end pitch return smoothly to 0.
        Asswipe.Client.Systems.Hands.DrawPhysics.ConstrainedBladeDrawPose(
            new Vector3(-0.21f, 0.95f, 0.05f), Quaternion.Identity, Vector3.Normalize(new Vector3(0f, 0.6f, 0.8f)),
            0.48f, 0.5f, true, out var midPos, out _, out float midPitch);
        Assert.True(midPitch > 0.15f);
        float midR = MathF.Sqrt(midPos.X * midPos.X + (midPos.Z - 0.015f) * (midPos.Z - 0.015f));
        Assert.True(midR >= 0.224f);
    }
}
