using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.YAML;
using Silk.NET.Assimp;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The machines', tools' and body parts' models, as the client reads them, and the materials their entities give them.</summary>
[Collection("Game")]
public sealed class MachineModelTests
{
    private const string Folder = "Assets/Models/Machines/Placeholders/";

    private static readonly Lazy<PrototypeManager> Loaded = new(() =>
    {
        var protos = new Core().PrototypeManager;
        foreach (var folder in new[] { "Entities", "Wormholes" })
            protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", folder));
        return protos;
    });

    /// <summary>The client's model reader without a graphics card: reading a file needs only its importer.</summary>
    private static readonly VulkanMeshManager Meshes = Reader();
    private static VulkanMeshManager Reader()
    {
        var reader = (VulkanMeshManager)RuntimeHelpers.GetUninitializedObject(typeof(VulkanMeshManager));
        typeof(VulkanMeshManager).GetField("_assimp", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(reader, Assimp.GetApi());
        return reader;
    }
    internal static MeshData Read(string path) => Meshes.ReadFile(Path.Combine(ScenarioRun.RepositoryRoot(), path));

    private static (Vector3 Min, Vector3 Max) Bounds(MeshData mesh) =>
        (mesh.Vertices.Aggregate(new Vector3(9f), (m, v) => Vector3.Min(m, v.Position)), mesh.Vertices.Aggregate(new Vector3(-9f), (m, v) => Vector3.Max(m, v.Position)));

    /// <summary>The board's code places things by these sizes.</summary>
    [Fact]
    public void BoardModelsHaveTheSizesTheBoardCountsOn()
    {
        Vector3 Size(string file) { var (min, max) = Bounds(Read(Folder + file)); return max - min; }
        void Same(Vector2 size, string file) => Assert.True(Vector2.Distance(size, new Vector2(Size(file).X, Size(file).Y)) < 1e-4f, file);
        Same(BoardBays.BoardSize, "circuit_board.glb");
        Same(BoardBays.HalfSize * 2f, "board_cover.glb");
        foreach (var kind in new[] { "level", "gate", "memory", "actuator" }) Same(BoardEditing.PartSize, $"board_block_{kind}.glb");
        Assert.Equal(1f, Size("board_wire.glb").X, 4);
        Assert.Equal(1f, Size("board_axle.glb").X, 4);
    }

    [Theory]
    [InlineData(Folder)]
    [InlineData("Assets/Models/Tools/Placeholders/")]
    [InlineData("Assets/Models/Furniture/Placeholders/")]
    [InlineData("Assets/Models/Body/")]
    public void EveryModelHasItsRealSizeAndUsesAllItsMaterials(string folder)
    {
        var used = new HashSet<string>();
        foreach (var proto in Loaded.Value.EntityPrototypeIds.Select(id => Loaded.Value.TryGetEntityPrototype(id)!))
        {
            if (!proto.Components.TryGetValue("LoadMesh", out var fields)) continue;
            Assert.True(Loaded.Value.TryCreateComponent("LoadMesh", fields, proto.ID, out var built));
            string path = ((LoadMeshComponent)built!).MeshPath;
            if (path?.StartsWith(folder, StringComparison.Ordinal) != true) continue;
            used.Add(Path.GetFileName(path));

            // A model is saved at its real size (m), about its middle. Only wires and axles on a board are stretched, from 1 m to their length.
            Assert.True(Loaded.Value.TryCreateComponent("Transform", proto.Components["Transform"], proto.ID, out var transform));
            Assert.Equal(Vector3.One, ((TransformComponent)transform!).Scale);
            var mesh = Read(path);
            var (min, max) = Bounds(mesh);
            Assert.True((min + max).Length() < 1e-4f, $"{proto.ID}: {min} to {max}");
            if (proto.Components.TryGetValue("LooseBody", out var loose) && Loaded.Value.TryCreateComponent("LooseBody", loose, proto.ID, out var body))
                Assert.True(Vector3.Distance(((LooseBodyComponent)body!).Dimensions, max - min) < 0.03f, $"{proto.ID}: {max - min}");

            Assert.True(Loaded.Value.TryCreateComponent("Material", proto.Components["Material"], proto.ID, out var material));
            int count = ((MaterialComponent)material!).Slots!.Count;
            var picked = mesh.Vertices.Select(v => (int)(v.UV1.X * count)).Distinct().Order();
            Assert.True(picked.SequenceEqual(Enumerable.Range(0, count)), $"{proto.ID} has {count} materials, its model picks {string.Join(", ", picked)}");
        }
        var files = System.IO.Directory.GetFiles(Path.Combine(ScenarioRun.RepositoryRoot(), folder)).Select(Path.GetFileName);
        Assert.Equal(files.Order(), used.Order());
    }

    [Theory]
    [InlineData("board_wire.glb")]
    [InlineData("board_axle.glb")]
    public void AWireIsRoundWithThinnerEnds(string file)
    {
        var vertices = Read(Folder + file).Vertices;
        var sides = vertices.Where(v => MathF.Abs(v.Normal.X) < 0.5f).ToList();
        // Smooth: a side's normal points straight out from the middle.
        Assert.All(sides, v => Assert.True(Vector3.Dot(v.Normal, Vector3.Normalize(new Vector3(0f, v.Position.Y, v.Position.Z))) > 0.999f));
        float Thickness(IEnumerable<Asswipe.Client.Graphics.Buffers.Vertex> of) => of.Max(v => v.Position.Y);
        Assert.True(Thickness(vertices.Where(v => MathF.Abs(v.Position.X) > 0.49f)) < 0.7f * Thickness(vertices));
    }

    [Fact]
    public void TheCircuitBoardHasOpenHoles()
    {
        // A line through a tile's middle hits nothing; one beside the hole goes in and out.
        var board = Read(Folder + "circuit_board.glb");
        int Hits(float x, float y)
        {
            int hits = 0;
            for (int i = 0; i < board.Indices.Length; i += 3)
            {
                Vector2 At(int k) { var p = board.Vertices[board.Indices[i + k]].Position; return new Vector2(p.X - x, p.Y - y); }
                var (a, b, c) = (At(0), At(1), At(2));
                float Side(Vector2 p, Vector2 q) => p.X * q.Y - p.Y * q.X;
                var (ab, bc, ca) = (Side(a, b), Side(b, c), Side(c, a));
                if (MathF.Abs(ab + bc + ca) > 1e-12f && (ab > 0f && bc > 0f && ca > 0f || ab < 0f && bc < 0f && ca < 0f)) hits++;
            }
            return hits;
        }
        Assert.Equal(0, Hits(0.04001f, 0.04002f));
        Assert.Equal(2, Hits(0.0661f, 0.04002f));
    }
}
