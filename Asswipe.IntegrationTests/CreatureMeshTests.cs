using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.YAML;
using Xunit;
using Xunit.Abstractions;

namespace Asswipe.IntegrationTests;

/// <summary>Body parts that are joined into one creature: the skin, its UV map, its bones.</summary>
[Collection("Game")]
public sealed class CreatureMeshTests(ITestOutputHelper output)
{
    internal static readonly Lazy<PrototypeManager> Loaded = new(() =>
    {
        var protos = new Core().PrototypeManager;
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Creatures"));
        return protos;
    });
    private static readonly Lazy<MeshData> Made = new(() => CreatureMesh.Build("ClayGrub", Loaded.Value, _ => throw new InvalidOperationException()));

    private static MeshData Grub => Made.Value;
    private static CreaturePartPrototype Part(string id) => Loaded.Value.TryIndex<CreaturePartPrototype>(id)!;
    private static PartSkin Skin(MeshData mesh, int area = 0) => PartSkin.From(mesh.Vertices, mesh.Indices, area);

    /// <summary>An arm like the stand-in, straight out of the side of the torso, joined with a blend.</summary>
    private static (PartSkin Joined, PartSkin Torso, PartSkin Arm) Joined(float blend, float turnDegrees = -90f, float x = 0.12f)
    {
        var torso = Skin(ClayMesh.Build(Part("ClayTorso")));
        var arm = Skin(ClayMesh.Build(Part("ClayArm")), 1);
        var place = Matrix4x4.CreateRotationZ(turnDegrees * MathF.PI / 180f) * Matrix4x4.CreateTranslation(x, 0.95f, 0f);
        for (int i = 0; i < arm.Points.Count; i++)
        {
            arm.Points[i] = Vector3.Transform(arm.Points[i], place);
            arm.Bones[i] = arm.Bones[i].From(5);
        }
        for (int i = 0; i < arm.Corners.Count; i++) arm.Corners[i] = arm.Corners[i] with { Normal = Vector3.TransformNormal(arm.Corners[i].Normal, place) };
        return (PartJoin.Join(torso, arm, blend, 2), torso, arm);
    }

    private static float Volume(PartSkin skin)
    {
        float six = 0f;
        for (int i = 0; i < skin.Corners.Count; i += 3)
            six += Vector3.Dot(skin.Points[skin.Corners[i].Point], Vector3.Cross(skin.Points[skin.Corners[i + 1].Point], skin.Points[skin.Corners[i + 2].Point]));
        return six / 6f;
    }

    private static void AssertClosed(PartSkin skin)
    {
        var edges = new HashSet<(int, int)>();
        for (int i = 0; i < skin.Corners.Count; i += 3)
            for (int k = 0; k < 3; k++) Assert.True(edges.Add((skin.Corners[i + k].Point, skin.Corners[i + (k + 1) % 3].Point)), "two triangles go over an edge the same way");
        Assert.DoesNotContain(edges, e => !edges.Contains((e.Item2, e.Item1)));
    }

    [Fact]
    public void PaintFadesAcrossAJoin()
    {
        var creature = CreatureAuthoring.Clone(Loaded.Value.TryIndex<CreaturePrototype>("ClayGrub")!, "Painted");
        Assert.All(Grub.Vertices, v => Assert.True(v.Color == Vector4.One && v.UV1.Y == 0f));
        creature.Paint = new CreaturePaint { Color = new(1, 0, 0), Pattern = PaintPattern.Bands };
        creature.Parts[0].Paint = new CreaturePaint { Color = new(0, 0, 1), Pattern = PaintPattern.Spots };
        var mesh = CreatureMesh.Build(creature, Loaded.Value, _ => throw new InvalidOperationException(), out _);
        static int Pattern(Vertex v) => (int)v.UV1.Y >> 21 & 3;
        foreach (var v in mesh.Vertices)
        {
            Assert.InRange(v.Color.X + v.Color.Z, 0.999f, 1.001f);
            Assert.True(v.UV1.Y >= PaintCode.Plain);
            if (v.Position.Y > 1.3f || v.Position.Y < 0.5f && MathF.Abs(v.Position.X) < 0.2f) Assert.True(v.Color == new Vector4(1, 0, 0, 1) && Pattern(v) == (int)PaintPattern.Bands);
            // Where the pattern changes there is none.
            if (Pattern(v) == 0) Assert.InRange(v.Color.W, 0f, 0.4f);
        }
        Assert.Contains(mesh.Vertices, v => v.Color.X is > 0.4f and < 0.6f);
        foreach (int side in new[] { -1, 1 }) Assert.Contains(mesh.Vertices, v => v.Position.X * side > 0.5f && v.Color == new Vector4(0, 0, 1, 1) && Pattern(v) == (int)PaintPattern.Spots);
    }

    [Fact]
    public void ClayIsClosedAndOnlyOpenAtItsRoot()
    {
        var torso = Skin(ClayMesh.Build(Part("ClayTorso")));
        AssertClosed(torso);
        Assert.True(Volume(torso) > 0.05f);
        Assert.Equal(16, Assert.Single(Skin(ClayMesh.Build(Part("ClayArm"))).Rings()).Count);
    }

    [Fact]
    public void TheDistanceToASkinKnowsItsInside()
    {
        var (surface, _) = Skin(ClayMesh.Build(Part("ClayTorso"))).Closed(out _);
        Assert.InRange(surface.Distance(new Vector3(0, 0.9f, 0)).Distance, -0.24f, -0.21f);
        var (outside, way) = surface.Distance(new Vector3(1f, 0.9f, 0));
        Assert.InRange(outside, 0.75f, 0.79f);
        Assert.True(way.X > 0.99f);
    }

    [Theory]
    [InlineData(0f, -90f)]
    [InlineData(0.02f, -90f)]
    [InlineData(0.08f, -90f)]
    [InlineData(0.15f, -90f)]
    [InlineData(0.08f, -130f)]
    [InlineData(0.08f, -50f)]
    public void AJoinedSkinHasNoGapAndNoFolds(float blend, float turn)
    {
        var (joined, torso, _) = Joined(blend, turn);
        AssertClosed(joined);
        Assert.True(Volume(joined) > Volume(torso) + 0.003f);
        int wrong = 0;
        float worst = 1f;
        for (int i = 0; i < joined.Corners.Count; i += 3)
        {
            Vector3 a = joined.Points[joined.Corners[i].Point], face = Vector3.Cross(joined.Points[joined.Corners[i + 1].Point] - a, joined.Points[joined.Corners[i + 2].Point] - a);
            if (face.Length() < 1e-7f) continue;
            var mean = joined.Corners[i].Normal + joined.Corners[i + 1].Normal + joined.Corners[i + 2].Normal;
            float along = Vector3.Dot(Vector3.Normalize(face), Vector3.Normalize(mean));
            worst = MathF.Min(worst, along);
            if (along < 0.3f) wrong++;
        }
        output.WriteLine($"{joined.Corners.Count / 3} triangles, {wrong} against their normals, worst {worst}");
        Assert.Equal(0, wrong);
    }

    [Fact]
    public void TheCreaseIsRoundedAndTheRestIsLeftAlone()
    {
        const float blend = 0.08f;
        var (joined, torso, arm) = Joined(blend);
        var (body, _) = torso.Closed(out _);
        var (part, _) = arm.Closed(out _);
        float lifted = 0f, off = 0f;
        foreach (var p in joined.Points)
        {
            float a = body.Distance(p).Distance, b = part.Distance(p).Distance;
            lifted = MathF.Max(lifted, MathF.Min(a, b));
            off = MathF.Max(off, MathF.Abs(PartJoin.Smooth(a, b, blend)));
        }
        output.WriteLine($"lifted {lifted * 100:0.00} cm, off the smooth shape by {off * 1000:0.00} mm");
        // By a quarter of the blend at the crease.
        Assert.InRange(lifted, 0.014f, 0.021f);
        Assert.True(off < 0.002f);
        var hand = arm.Points.MaxBy(p => p.X);
        Assert.Contains(joined.Points, p => Vector3.Distance(p, hand) < 1e-6f);
        var head = torso.Points.MaxBy(p => p.Y);
        Assert.Contains(joined.Points, p => Vector3.Distance(p, head) < 1e-6f);
    }

    [Fact]
    public void SkinAtTheJoinFollowsBothParts()
    {
        var (joined, _, _) = Joined(0.08f);
        Assert.All(joined.Bones, b => Assert.InRange(b.Weights.X + b.Weights.Y + b.Weights.Z + b.Weights.W, 0.999f, 1.001f));
        float OfArm(BoneShares b) => (b.Bones.X >= 5 ? b.Weights.X : 0) + (b.Bones.Y >= 5 ? b.Weights.Y : 0) + (b.Bones.Z >= 5 ? b.Weights.Z : 0) + (b.Bones.W >= 5 ? b.Weights.W : 0);
        Assert.Contains(joined.Bones, b => OfArm(b) is > 0.35f and < 0.65f);
        // No tear: neighbors never follow very different bones.
        float jump = 0f;
        for (int i = 0; i < joined.Corners.Count; i++)
            jump = MathF.Max(jump, MathF.Abs(OfArm(joined.Bones[joined.Corners[i].Point]) - OfArm(joined.Bones[joined.Corners[i - i % 3 + (i + 1) % 3].Point])));
        output.WriteLine($"largest jump {jump}");
        Assert.True(jump < 0.7f);
    }

    [Fact]
    public void PartsThatDontMeetAreRefused()
    {
        Assert.Throws<InvalidOperationException>(() => Joined(0.08f, x: 1f));
        // All the way through and out of the other side.
        Assert.Throws<InvalidOperationException>(() => Joined(0.02f, turnDegrees: 90f, x: 0.28f));
    }

    [Fact]
    public void ACreatureIsOneClosedSkinOnOneSkeleton()
    {
        AssertClosed(Skin(Grub));
        var skeleton = Grub.Skeleton!;
        Assert.Equal(["hips", "spine", "chest", "neck", "head", "upper_arm.L", "forearm.L", "hand.L", "upper_arm.R", "forearm.R", "hand.R"], skeleton.BoneNames);
        Assert.All(Grub.Vertices, v => Assert.True(v.BoneIndices.X < skeleton.BoneCount && MathF.Abs(v.Normal.Length() - 1f) < 1e-3f));

        // Every bone rests where its bind pose is, so the skin does too.
        void Look(AssimpNodeData node, Matrix4x4 above)
        {
            var at = node.Transformation * above;
            if (skeleton.BoneInfo.TryGetValue(node.Name, out var bone))
            {
                var still = bone.InvBindPose * at;
                Assert.True((still - Matrix4x4.Identity) is var d && MathF.Abs(d.M11) + MathF.Abs(d.M22) + MathF.Abs(d.M33) + d.Translation.Length() < 1e-3f, node.Name);
            }
            foreach (var child in node.Children) Look(child, at);
        }
        Look(skeleton.RootNode, Matrix4x4.Identity);
    }

    [Fact]
    public void BothArmsAreTheSame()
    {
        Vector3 At(string bone) => Matrix4x4.Invert(Grub.Skeleton!.BoneInfo[bone].InvBindPose, out var at) ? at.Translation : default;
        Assert.True(At("hand.L").X > 0.4f);
        Assert.True(Vector3.Distance(At("hand.L") * new Vector3(-1, 1, 1), At("hand.R")) < 1e-4f);
        Assert.InRange(Grub.Vertices.Max(v => v.Position.X) + Grub.Vertices.Min(v => v.Position.X), -1e-3f, 1e-3f);
    }

    [Fact]
    public void NoTwoPlacesShareAPixelOfTheDamageMap()
    {
        const int size = 512;
        var owner = new int[size * size];
        int overlaps = 0, used = 0;
        var pieces = Pieces(Grub);
        for (int t = 0; t < Grub.Indices.Length; t += 3)
        {
            Vector2 a = Grub.Vertices[Grub.Indices[t]].UV0, b = Grub.Vertices[Grub.Indices[t + 1]].UV0, c = Grub.Vertices[Grub.Indices[t + 2]].UV0;
            Assert.All(new[] { a, b, c }, uv => Assert.True(uv is { X: >= 0f and <= 1f, Y: >= 0f and <= 1f }));
            var (low, high) = (Vector2.Min(a, Vector2.Min(b, c)) * size, Vector2.Max(a, Vector2.Max(b, c)) * size);
            for (int y = (int)low.Y; y <= Math.Min(size - 1, (int)high.Y); y++)
                for (int x = (int)low.X; x <= Math.Min(size - 1, (int)high.X); x++)
                {
                    var p = new Vector2(x + 0.5f, y + 0.5f) / size;
                    float ab = Side(a, b, p), bc = Side(b, c, p), ca = Side(c, a, p);
                    if (!(ab > 0 && bc > 0 && ca > 0 || ab < 0 && bc < 0 && ca < 0)) continue;
                    int mine = pieces[t / 3] + 1;
                    if (owner[y * size + x] == 0) used++;
                    else if (owner[y * size + x] != mine) overlaps++;
                    owner[y * size + x] = mine;
                }
        }
        output.WriteLine($"{used * 100f / owner.Length:0}% of the map used by {pieces.Distinct().Count()} areas");
        Assert.Equal(5, pieces.Distinct().Count());
        Assert.Equal(0, overlaps);
        Assert.True(used > owner.Length / 4);

        static float Side(Vector2 a, Vector2 b, Vector2 p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
    }

    /// <summary>For each triangle, which connected piece of the UV map it is in.</summary>
    private static int[] Pieces(MeshData mesh)
    {
        var group = Enumerable.Range(0, mesh.Vertices.Length).ToArray();
        var known = new Dictionary<Vector2, int>();
        int Root(int i) { while (group[i] != i) i = group[i] = group[group[i]]; return i; }
        for (int i = 0; i < mesh.Vertices.Length; i++)
            if (!known.TryAdd(mesh.Vertices[i].UV0, i)) group[Root(i)] = Root(known[mesh.Vertices[i].UV0]);
        for (int t = 0; t < mesh.Indices.Length; t += 3)
            for (int k = 1; k < 3; k++) group[Root((int)mesh.Indices[t])] = Root((int)mesh.Indices[t + k]);
        return Enumerable.Range(0, mesh.Indices.Length / 3).Select(t => Root((int)mesh.Indices[t * 3])).ToArray();
    }
}
