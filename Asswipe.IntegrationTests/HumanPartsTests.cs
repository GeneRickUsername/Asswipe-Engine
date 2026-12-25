using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The human body that is put together from parts is the model they were cut from.</summary>
[Collection("Game")]
public sealed class HumanPartsTests
{
    private const string Id = "Human", Whole = "Assets/Models/character.fbx";

    private static readonly Lazy<MeshData> Model = new(() => Read(Whole));
    private static readonly Lazy<MeshData> Made = new(() => CreatureMesh.Build(Id, CreatureMeshTests.Loaded.Value, Read));

    private static CreaturePrototype Human => CreatureMeshTests.Loaded.Value.TryIndex<CreaturePrototype>(Id)!;
    private static MeshData Read(string path) => MachineModelTests.Read(path);

    [Fact]
    public void HasTheSameBones()
    {
        var (model, made) = (Model.Value.Skeleton!, Made.Value.Skeleton!);
        Assert.Equal(model.BoneNames.Order(StringComparer.Ordinal), made.BoneNames.Order(StringComparer.Ordinal));
        foreach (string bone in model.BoneNames)
        {
            var (a, b) = (model.BoneInfo[bone].InvBindPose, made.BoneInfo[bone].InvBindPose);
            for (int i = 0; i < 16; i++) Assert.Equal(a[i / 4, i % 4], b[i / 4, i % 4], 1e-4f);
        }
    }

    /// <summary>The model is open at the eyes, where the head has sockets. The cuts would be open edges, if they weren't sewn.</summary>
    [Fact]
    public void HasNoSeams()
    {
        static int Open(MeshData mesh) => PartSkin.From(mesh.Vertices, mesh.Indices, 0).Rings().Count();
        Assert.NotEqual(0, Open(Model.Value));
        Assert.Equal(0, Open(Made.Value));
    }

    /// <summary>The model's eyecaps are on no bone. The body has eye organs instead.</summary>
    [Fact]
    public void HasTheSameSkinOnTheSameBones()
    {
        var made = Made.Value.Vertices.ToLookup(v => Cell(v.Position));
        foreach (var v in Model.Value.Vertices.Where(v => v.BoneWeights != default))
            Assert.True(Near(v.Position).SelectMany(cell => made[cell]).Any(o => Alike(v, o)), $"the skin at {v.Position} is gone or has changed");
    }

    [Fact]
    public void APartThatFitsCantBeMoved()
    {
        var moved = CreatureAuthoring.Clone(Human, "Moved");
        moved.Parts[0].Offset = new Vector3(0f, 0.1f, 0f);
        Assert.Throws<InvalidOperationException>(() => CreatureMesh.Build(moved, CreatureMeshTests.Loaded.Value, Read, out _));
    }

    [Fact]
    public void IsSavedAsItIs()
    {
        string text = File.ReadAllText(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Creatures", "Human.yml")).Replace("\r\n", "\n");
        string saved = CreatureAuthoring.Patch(text, Human)!;
        Assert.Contains("posed: true", saved);
        Assert.Equal(Human.Parts.Count, saved.Split("fits: true").Length - 1);
    }

    private const float CellSize = 1e-3f;
    private static (int, int, int) Cell(Vector3 p) => ((int)MathF.Floor(p.X / CellSize), (int)MathF.Floor(p.Y / CellSize), (int)MathF.Floor(p.Z / CellSize));

    private static IEnumerable<(int, int, int)> Near(Vector3 p)
    {
        var (x, y, z) = Cell(p);
        for (int i = 0; i < 27; i++) yield return (x + i % 3 - 1, y + i / 3 % 3 - 1, z + i / 9 - 1);
    }

    private static bool Alike(Vertex a, Vertex b)
    {
        if (Vector3.Distance(a.Position, b.Position) > 1e-4f || Vector3.Distance(a.Normal, b.Normal) > 1e-3f) return false;
        if (Vector2.Distance(a.UV0, b.UV0) > 1e-4f || Vector2.Distance(a.UV1, b.UV1) > 1e-4f) return false;
        var (left, right) = (Shares(a, Model.Value), Shares(b, Made.Value));
        return left.Keys.Union(right.Keys).All(bone => MathF.Abs(left.GetValueOrDefault(bone) - right.GetValueOrDefault(bone)) < 1e-3f);
    }

    private static Dictionary<string, float> Shares(Vertex v, MeshData mesh)
    {
        var shares = new Dictionary<string, float>();
        for (int i = 0; i < 4; i++)
            if (v.BoneWeights[i] > 0f) shares[mesh.Skeleton!.BoneNames[(int)v.BoneIndices[i]]] = v.BoneWeights[i];
        return shares;
    }
}
