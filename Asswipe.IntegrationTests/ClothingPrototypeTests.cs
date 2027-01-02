using System.Numerics;
using Asswipe.Client.Graphics.Clothing;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.YAML;
using Xunit;
using Xunit.Abstractions;

namespace Asswipe.IntegrationTests;

/// <summary>Clothing as entities: what a child takes from its parent, how the workshop writes it, and the clothes that come with the game.</summary>
[Collection("Game")]
public sealed class ClothingPrototypeTests(ITestOutputHelper output)
{
    private const string Pants = """
        - type: entity
          id: Pants
          components:
          - type: Transform
          - type: ArmorPiece
            name: Pants
            socket: Legs
          - type: Clothing
            layer: 2
            soft:
              Legs: { kind: Pants, loose: 0.01, color: [0.1, 0.2, 0.3] }
            hard:
              Button: { mesh: a.obj, bone: hips }
        - type: entity
          id: Flared
          parent: Pants
          components:
          - type: Clothing
            soft:
              Legs: { flare: 0.2 }
        - type: entity
          id: Short
          parent: Flared
          components:
          - type: Clothing
            soft:
              Legs: { leg: 0.4 }
              Belt: { kind: Belt }
            hard:
              Button: { off: true }
        """;

    private static PrototypeManager Fresh()
    {
        var protos = new Core().PrototypeManager;
        protos.RegisterEntityText(Pants);
        return protos;
    }

    private static ClothingComponent Of(PrototypeManager protos, string id) => HardModel.Component<ClothingComponent>(id, "Clothing", protos)!.Value;
    private static ArmorPieceComponent Piece(PrototypeManager protos, string id) => HardModel.Component<ArmorPieceComponent>(id, "ArmorPiece", protos)!.Value;

    [Fact]
    public void AChildChangesSingleNumbersOfItsParentsParts()
    {
        var protos = Fresh();
        var (pants, flared, shorts) = (Of(protos, "Pants"), Of(protos, "Flared"), Of(protos, "Short"));
        Assert.Equal(0f, pants.Soft["Legs"].Flare);
        Assert.Equal((0.2f, 0.01f, SoftKind.Pants, 2), (flared.Soft["Legs"].Flare, flared.Soft["Legs"].Loose, flared.Soft["Legs"].Kind, flared.Layer));
        Assert.Equal(new Vector3(0.1f, 0.2f, 0.3f), flared.Soft["Legs"].Color);
        Assert.Equal((0.2f, 0.4f), (shorts.Soft["Legs"].Flare, shorts.Soft["Legs"].Leg));
        Assert.Equal(2, shorts.WornSoft.Count());
        Assert.Empty(shorts.WornHard);
        Assert.Single(flared.WornHard);
    }

    [Fact]
    public void AChangeToTheParentReachesItsChildren()
    {
        var protos = Fresh();
        protos.RegisterEntityText(Pants.Split("- type: entity\n  id: Flared")[0].Replace("loose: 0.01", "loose: 0.03"));
        Assert.Equal((0.03f, 0.2f), (Of(protos, "Flared").Soft["Legs"].Loose, Of(protos, "Flared").Soft["Legs"].Flare));
        Assert.Equal((0.03f, 0.4f), (Of(protos, "Short").Soft["Legs"].Loose, Of(protos, "Short").Soft["Legs"].Leg));
        protos.ReloadEntityComponent("Flared", "Clothing", "- type: entity\n  id: Flared\n  parent: Pants\n  components:\n  - type: Clothing\n    soft:\n      Legs: { flare: 0.05 }\n");
        Assert.Equal((0f, 0.05f, 0.05f), (Of(protos, "Pants").Soft["Legs"].Flare, Of(protos, "Flared").Soft["Legs"].Flare, Of(protos, "Short").Soft["Legs"].Flare));
    }

    [Fact]
    public void WhatIsWrittenHasOnlyTheDifferencesAndReadsTheSame()
    {
        var protos = Fresh();
        var parent = Of(protos, "Pants");
        var changed = Of(protos, "Pants");
        changed.Soft["Legs"].Flare = 0.15f;
        changed.Soft["Cord"] = new SoftPart { Kind = SoftKind.Belt, Width = 0.02f };
        changed.Hard.Remove("Button");
        var piece = Piece(protos, "Pants");
        string text = ClothingAuthoring.NewFile("Mine", "Pants", piece, piece, changed, parent);
        output.WriteLine(text);
        Assert.DoesNotContain("loose", text);
        Assert.DoesNotContain("ArmorPiece", text);
        protos.RegisterEntityText(text);
        var read = Of(protos, "Mine");
        Assert.Equal((0.15f, 0.01f, 0.02f), (read.Soft["Legs"].Flare, read.Soft["Legs"].Loose, read.Soft["Cord"].Width));
        Assert.Empty(read.WornHard);
        Assert.Equal("Legs", Piece(protos, "Mine").Socket);

        protos.RegisterEntityText(ClothingAuthoring.NewFile("Alone", null, piece, null, changed, null));
        Assert.Equal(text.Replace("Mine", "Alone"), ClothingAuthoring.NewFile("Alone", "Pants", piece, piece, Of(protos, "Alone"), parent));
    }

    public static TheoryData<string> Shipped()
    {
        var ids = new TheoryData<string>();
        foreach (string id in ClothMeshTests.Loaded.Value.EntityPrototypeIds.Where(id => HardModel.Component<ClothingComponent>(id, "Clothing", ClothMeshTests.Loaded.Value) != null)) ids.Add(id);
        return ids;
    }

    /// <summary>Its hard parts sit on the cloth, or on the body if there is no cloth there.</summary>
    [Theory]
    [MemberData(nameof(Shipped))]
    public void TheClothesOfTheGameCanBeMade(string id)
    {
        var protos = ClothMeshTests.Loaded.Value;
        var body = ClothMeshTests.Body.Value;
        var clothing = Of(protos, id);
        Assert.NotEmpty(clothing.WornSoft);
        string folder = Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes");
        string sockets = File.ReadAllText(Path.Combine(folder, "Entities", "PlayerEntity.yml"));
        Assert.Contains($"name: \"{Piece(protos, id).Socket}\"", sockets);

        var cloth = new List<Vector3>();
        foreach (var (name, part) in clothing.WornSoft)
        {
            var mesh = ClothMesh.Build(body, part, clothing.Layer);
            Assert.True(mesh.Indices.Length > 0, $"{name} covers nothing");
            Assert.True(part.Material.Length == 0 || protos.TryIndex<Asswipe.Shared.Prototypes.Body.LayerMaterialPrototype>(part.Material) != null, part.Material);
            cloth.AddRange(mesh.Vertices.Select(v => v.Position));
        }
        foreach (var (name, part) in clothing.WornHard)
        {
            var model = HardModel.Of(part, protos);
            var shape = MachineModelTests.Read(model.Mesh);
            var (at, turn) = HardPose.Of(part).Resting(body);
            var points = shape.Vertices.Select(v => at + Vector3.Transform((v.Position + model.MeshOffset) * part.Scale, turn)).ToList();
            float near = points.Min(p => cloth.Min(c => Vector3.Distance(c, p)));
            output.WriteLine($"{name}: {near * 1000f:F0} mm off, from {points.Aggregate(Vector3.Min)} to {points.Aggregate(Vector3.Max)}; cloth there {cloth.Where(c => MathF.Abs(c.X) < 0.02f && MathF.Abs(c.Y - at.Y) < 0.03f).Select(c => c.Z).DefaultIfEmpty().Max()}");
            Assert.True(near < 0.02f, $"{name} is {near} m off the cloth");
        }
    }
}
