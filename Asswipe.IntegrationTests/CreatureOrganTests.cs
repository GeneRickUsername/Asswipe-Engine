using System.Numerics;
using Asswipe.Client.Systems.Editor;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Where organs are, how big they are to hit, and how the Creature Editor writes them down.</summary>
[Collection("Game")]
public sealed class CreatureOrganTests
{
    private static string Prototypes => Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes");

    private static ColliderPose At(float x, float y = 0f, float z = 0f, Quaternion? turn = null) => new(new Vector3D<double>(5000 + x, y, z), turn ?? Quaternion.Identity);

    private static Matrix4X4<double> Bone(Quaternion q, double x, double y, double z) =>
        Matrix4X4.CreateFromQuaternion(new Quaternion<double>(q.X, q.Y, q.Z, q.W)) * Matrix4X4.CreateTranslation(new Vector3D<double>(x, y, z));

    [Fact]
    public void ABiggerOrganIsHitWhereASmallOneIsMissed()
    {
        var from = new Vector3D<double>(5000, 0.08, -1);
        Assert.False(OrganShape.PathHits(from, Vector3.UnitZ, 2f, At(0f), new Vector3(0.05f)));
        Assert.True(OrganShape.PathHits(from, Vector3.UnitZ, 2f, At(0f), new Vector3(0.1f)));
        Assert.False(OrganShape.PathHits(from, Vector3.UnitZ, 0.5f, At(0f), new Vector3(0.1f)));
    }

    [Fact]
    public void ATurnedOrganIsHitWhereItIsNow()
    {
        var (from, half) = (new Vector3D<double>(5000, 0.08, -1), new Vector3(0.1f, 0.02f, 0.02f));
        Assert.False(OrganShape.PathHits(from, Vector3.UnitZ, 2f, At(0f), half));
        Assert.True(OrganShape.PathHits(from, Vector3.UnitZ, 2f, At(0f, turn: Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f)), half));
    }

    [Fact]
    public void AnOrganComesBackFromTheWorldWhereItWas()
    {
        var bone = Bone(Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.7f, 0.3f, -0.2f)), 5000, 20, -300);
        var organ = new OrganDefinition { Offset = new Vector3(0.1f, 0.2f, -0.05f), Rotation = Quaternion.CreateFromYawPitchRoll(-1f, 0.4f, 0.9f) };
        var other = new OrganDefinition();
        OrganShape.Place(other, bone, OrganShape.Pose(organ, bone));
        Assert.True(Vector3.Distance(organ.Offset, other.Offset) < 1e-3f);
        Assert.True(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(organ.Rotation), other.Rotation)) > 0.99999f);
    }

    [Fact]
    public void AMirroredOrganIsTheSameShapeAcrossTheMiddle()
    {
        var turn = Quaternion.CreateFromYawPitchRoll(0.4f, 0.2f, 0.9f);
        var there = OrganShape.Mirror(At(0.1f, 1f, 0.05f, turn), new Vector3D<double>(5000, 0, 0), Quaternion.Identity);
        Assert.True((there.Center - new Vector3D<double>(4999.9, 1, 0.05)).Length < 1e-4);
        // Its long way points where a mirror shows it, and an ellipsoid is the same both ways around.
        var expected = Vector3.Transform(Vector3.UnitY, turn) * new Vector3(-1f, 1f, 1f);
        Assert.True(MathF.Abs(Vector3.Dot(expected, Vector3.Transform(Vector3.UnitY, there.Rotation))) > 0.9999f);
    }

    [Fact]
    public void OrgansClipOnlyWhenTheyAreInEachOther()
    {
        var half = new Vector3(0.05f);
        Assert.Equal(0f, OrganShape.Overlap(At(0f), half, At(0.11f), half));
        Assert.InRange(OrganShape.Overlap(At(0f), half, At(0.08f), half), 0.015f, 0.021f);
        Assert.True(OrganShape.Overlap(At(0f), half, At(0f), new Vector3(0.01f)) > 0.03f);
    }

    [Theory]
    [InlineData(0f, 0f, 0.5f)]    // over the face
    [InlineData(-2f, 0f, 2f)]     // past a side
    [InlineData(3f, 3f, 3f)]      // past a corner
    public void TheNearestPointOfATriangleIsTheNearest(float x, float y, float z)
    {
        var o = new Vector3(x, y, z);
        Vector3 a = new Vector3(-1, -1, 0) - o, b = new Vector3(1, -1, 0) - o, c = new Vector3(0, 1, 0) - o;
        float best = float.MaxValue;
        for (int i = 0; i <= 200; i++)
            for (int j = 0; i + j <= 200; j++)
                best = MathF.Min(best, (a + (b - a) * (i / 200f) + (c - a) * (j / 200f)).Length());
        Assert.InRange(CreatureSkin.NearestToZero(a, b, c).Length(), best - 0.02f, best + 1e-4f);
    }

    [Fact]
    public void SavingChangesOnlyTheOrgans()
    {
        string before = File.ReadAllText(Path.Combine(Prototypes, "Entities", "HumanBody.yml"));
        var core = new Core();
        core.PrototypeManager.RegisterEntityText(before);
        var organs = Organs(core.PrototypeManager, "HumanBody");
        Assert.Equal(10, organs.Count);

        var heart = organs.Find(o => o.Id == "Heart")!;
        heart.HalfExtents = new Vector3(0.1f, 0.12f, 0.09f);
        heart.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        organs.Find(o => o.Id == "LungL")!.Lung = "Other";
        string after = EntityComponentAuthoring.Patch(before, "HumanBody", OrganAuthoring.ComponentName, indent => OrganAuthoring.Lines(new BodyComponent(), organs, indent))!;

        var changed = after.Split('\n').Except(before.Split('\n')).ToList();
        Assert.Equal(2, changed.Count(l => l.Contains("Heart") || l.Contains("LungL")));
        Assert.All(changed, l => Assert.Contains("id:", l));
        Assert.Equal(before.Split('\n').Length, after.Split('\n').Length);

        core.PrototypeManager.ReloadEntityComponent("HumanBody", OrganAuthoring.ComponentName, after);
        var read = Organs(core.PrototypeManager, "HumanBody");
        var saved = read.Find(o => o.Id == "Heart")!;
        Assert.Equal(heart.HalfExtents, saved.HalfExtents);
        Assert.True(Quaternion.Dot(heart.Rotation, saved.Rotation) > 0.9999f);
        Assert.Equal("Other", read.Find(o => o.Id == "LungL")!.Lung);
    }

    [Fact]
    public void ACreatureWithItsOwnOrgansLeavesItsParentAlone()
    {
        const string family = """
            - type: entity
              id: Parent
              components:
              - type: Body
                organs:
                - { id: Heart, kind: Heart, bone: chest, maxHealth: 10 }
            - type: entity
              id: Child
              parent: Parent
              components: []
            - type: entity
              id: Grandchild
              parent: Child
              components: []
            """;
        var protos = new Core().PrototypeManager;
        protos.RegisterEntityText(family);
        var organs = Organs(protos, "Child");
        organs[0].MaxHealth = 99f;
        string text = EntityComponentAuthoring.Patch(family, "Child", OrganAuthoring.ComponentName, indent => OrganAuthoring.Lines(new BodyComponent(), organs, indent))!;
        Assert.True(protos.ReloadEntityComponent("Child", OrganAuthoring.ComponentName, text));
        Assert.Equal((10f, 99f, 99f), (Organs(protos, "Parent")[0].MaxHealth, Organs(protos, "Child")[0].MaxHealth, Organs(protos, "Grandchild")[0].MaxHealth));
    }

    [Fact]
    public void TheEditorOffersEveryKindOfOrgan()
    {
        var protos = new Core().PrototypeManager;
        protos.LoadPrototypesFromDirectory(Path.Combine(Prototypes, "Body"));
        var rules = protos.TryIndex<CreatureEditorRulesPrototype>(CreatureEditorRulesPrototype.DefaultId)!;
        Assert.Equal(Enum.GetValues<OrganKind>().Order(), rules.Organs.Select(o => o.Kind).Order());
        Assert.Contains(OrganKind.Lung, rules.Pairs);
    }

    private static List<OrganDefinition> Organs(PrototypeManager protos, string id)
    {
        var proto = protos.TryGetEntityPrototype(id)!;
        Assert.True(protos.TryCreateComponent("Body", proto.Components["Body"], id, out var body));
        return ((BodyComponent)body!).Organs;
    }
}
