using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.YAML;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Body parts and organs as things of their own, which can be spawned.</summary>
public sealed class LooseBodyPartTests
{
    private static readonly PrototypeManager Protos = Load();

    private static PrototypeManager Load()
    {
        var protos = new Core().PrototypeManager;
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Entities"));
        return protos;
    }

    private static T Read<T>(string id, string component) where T : struct
    {
        var proto = Protos.TryGetEntityPrototype(id);
        Assert.True(proto != null, $"no entity {id}");
        Assert.True(proto.Components.TryGetValue(component, out var fields), $"{id} has no {component}");
        Assert.True(Protos.TryCreateComponent(component, fields, id, out var made));
        return (T)made!;
    }

    public static TheoryData<PartSlot> Slots => new(Enum.GetValues<PartSlot>());

    /// <summary>What comes out of a body is made as its slot and "Part".</summary>
    [Theory, MemberData(nameof(Slots))]
    public void EveryPartIsAnItemWithAModel(PartSlot slot)
    {
        string id = slot + "Part";
        Assert.Equal(slot, Read<BodyPartComponent>(id, "BodyPart").Slot);
        Assert.StartsWith("Assets/Models/Body/", Read<LoadMeshComponent>(id, "LoadMesh").MeshPath);
        Read<ItemComponent>(id, "Item");
    }

    /// <summary>One that was spawned and put into someone is no better or worse than the one that grew there.</summary>
    [Fact]
    public void ASpawnedOrganIsLikeOneOfAHuman()
    {
        foreach (var grown in Read<BodyComponent>("HumanBody", "Body").Organs)
        {
            var part = Read<BodyPartComponent>(grown.Kind + "Part", "BodyPart");
            Assert.Equal((grown.MaxHealth, grown.MaxHealth, grown.Bleed, grown.Pain), (part.Health, part.MaxHealth, part.Bleeds, part.Pain));
            Assert.Equal((OrganDefaults.Demand(grown.Kind), OrganDefaults.Shock(grown.Kind), OrganDefaults.Pressure(grown.Kind)), (part.Oxygen, part.Shock, part.Pressure));
            if (grown.Kind == OrganKind.Lung) Assert.Equal(grown.Lung, part.Lung);
        }
    }
}
