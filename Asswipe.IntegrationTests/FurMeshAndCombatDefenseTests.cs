using System.Numerics;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Nature;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Nature;
using Asswipe.Shared.Systems.Body;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>
/// Headless unit tests covering:
/// 1. Procedural shell-textured creature fur masking, per-part overrides, and zero-texture bone-local brushes.
/// 2. Skeletal foliage wind-bone hierarchy recording in <see cref="PlantGrower"/>.
/// 3. Guarding, blocking, directional guard-line matching, and riposte technique selection.
/// </summary>
public sealed class FurMeshAndCombatDefenseTests
{
    [Fact]
    public void CreatureFurMesh_WoollyCrawler_HasFurAndStripsBaldParts()
    {
        var protos = CreatureMeshTests.Loaded.Value;
        var woolly = protos.TryIndex<CreaturePrototype>("WoollyCrawler");
        Assert.NotNull(woolly);

        var bodyMesh = CreatureMesh.Build(woolly!, protos, _ => throw new InvalidOperationException(), out var sources);
        var (effFur, furMesh) = CreatureFurMesh.Build(woolly!, bodyMesh, sources);

        Assert.NotNull(effFur);
        Assert.NotNull(furMesh);
        Assert.True(effFur!.Length >= 0.025f);
        Assert.True(furMesh!.Indices.Length > 0);
        Assert.Contains(furMesh.Vertices, v => v.Color.W > 0.7f);

        // Now mark every attached part bald (Length = 0) and confirm the masked fur sub-mesh strips those triangles!
        var trimmed = CreatureAuthoring.Clone(woolly!, "TrimmedWoolly");
        foreach (var part in trimmed.Parts)
            part.Fur = new CreatureFur { Length = 0f };
        var (_, trimmedMesh) = CreatureFurMesh.Build(trimmed, bodyMesh, sources);
        Assert.NotNull(trimmedMesh);
        Assert.True(trimmedMesh!.Indices.Length < furMesh.Indices.Length,
            $"Expected bald limbs to be culled from fur sub-mesh ({trimmedMesh.Indices.Length} vs {furMesh.Indices.Length})");
    }

    [Fact]
    public void CreatureFurMesh_BoneLocalBrush_TrimsAndGrowsWithoutTextures()
    {
        var protos = CreatureMeshTests.Loaded.Value;
        var baseCreature = protos.TryIndex<CreaturePrototype>("WoollyCrawler")!;
        var bodyMesh = CreatureMesh.Build(baseCreature, protos, _ => throw new InvalidOperationException(), out var sources);

        // Apply a big trim stamp (LengthScale = 0) at bone 0 origin -> should reduce fur triangle count
        var shaved = CreatureAuthoring.Clone(baseCreature, "ShavedWoolly");
        shaved.FurBrushes.Add(new FurBrushStroke
        {
            Bone = bodyMesh.Skeleton!.BoneInfo.Keys.First(),
            LocalPos = Vector3.Zero,
            Radius = 0.65f,
            LengthScale = 0f,
        });
        var (_, fullFur) = CreatureFurMesh.Build(baseCreature, bodyMesh, sources);
        var (_, shavedFur) = CreatureFurMesh.Build(shaved, bodyMesh, sources);
        Assert.NotNull(fullFur);
        Assert.NotNull(shavedFur);
        Assert.True(shavedFur!.Indices.Length < fullFur!.Indices.Length,
            "A trim brush stamp should shave off local fur triangles.");

        // Bald creature with zero Fur and zero brushes returns null
        var bald = CreatureAuthoring.Clone(baseCreature, "BaldWoolly");
        bald.Fur = null;
        foreach (var p in bald.Parts) p.Fur = null;
        bald.FurBrushes.Clear();
        var (noFur, noMesh) = CreatureFurMesh.Build(bald, bodyMesh, sources);
        Assert.Null(noFur);
        Assert.Null(noMesh);
    }

    [Fact]
    public void PlantGrower_RecordsHierarchicalWindBones()
    {
        var protos = new Core().PrototypeManager;
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Nature", "Plants"));
        var tree = protos.TryIndex<PlantDesignPrototype>("BirchTree");
        Assert.NotNull(tree);

        var grown = PlantGrower.Grow(tree!);
        Assert.True(grown.Bones.Count > 10, $"Expected hierarchical wind bones on BirchTree, got {grown.Bones.Count}");
        Assert.Contains(grown.Bones, b => b.Depth == 0); // Trunk
        Assert.Contains(grown.Bones, b => b.Depth == 1); // Primary branches
        Assert.All(grown.Bones, b =>
        {
            Assert.True(float.IsFinite(b.Start.X) && float.IsFinite(b.Start.Y) && float.IsFinite(b.Start.Z));
            Assert.True(float.IsFinite(b.End.X) && float.IsFinite(b.End.Y) && float.IsFinite(b.End.Z));
            Assert.True(float.IsFinite(b.Pivot.X) && float.IsFinite(b.Pivot.Y) && float.IsFinite(b.Pivot.Z));
            Assert.True(b.Depth <= 3);
        });
    }

    [Fact]
    public void CombatRules_DefenseBlocks_RejectsUnraisedGuardAndMatchesGuardLines()
    {
        using var world = Arch.Core.World.Create();
        var dummyAttacker = world.Create();

        var unraised = new CombatActionComponent
        {
            Defense = AutoDefense.Intercept,
            DefendFrom = dummyAttacker,
            DefendTimer = -1f,
            DefendWeight = 0f,
            DefendVelocity = 0f,
        };
        Assert.False(CombatRules.DefenseBlocks(unraised));

        var rising = unraised;
        rising.DefendWeight = 0.10f;
        rising.DefendVelocity = 0.25f;
        Assert.True(CombatRules.DefenseBlocks(rising));

        var held = unraised;
        held.DefendWeight = 0.35f;
        held.DefendVelocity = 0f;
        Assert.True(CombatRules.DefenseBlocks(held));

        // Guard line matching rewards matching guard posture and penalizes opposite high/low line
        Assert.Equal(1, CombatRules.GuardLineMatch(CombatGuardKind.VomTag, AttackHeight.High));
        Assert.Equal(-1, CombatRules.GuardLineMatch(CombatGuardKind.VomTag, AttackHeight.Low));
        Assert.Equal(1, CombatRules.GuardLineMatch(CombatGuardKind.Pflug, AttackHeight.Mid));
        Assert.Equal(0, CombatRules.GuardLineMatch(CombatGuardKind.Pflug, AttackHeight.High));
        Assert.Equal(1, CombatRules.GuardLineMatch(CombatGuardKind.Alber, AttackHeight.Low));
        Assert.Equal(-1, CombatRules.GuardLineMatch(CombatGuardKind.Alber, AttackHeight.High));
        Assert.Equal(1, CombatRules.GuardLineMatch(CombatGuardKind.Jodan, AttackHeight.High));
        Assert.Equal(-1, CombatRules.GuardLineMatch(CombatGuardKind.Gedan, AttackHeight.High));
    }

    [Fact]
    public void CounterSystem_SelectsSchoolSpecificRipostes()
    {
        Assert.Equal(CombatTechniqueKind.Stich,
            CounterSystem.SelectRiposteTechnique(SwordSchool.WesternLongsword, UnarmedSchool.Nameless, true, MoveDirection.Forward, false));
        Assert.Equal(CombatTechniqueKind.Zwerchhau,
            CounterSystem.SelectRiposteTechnique(SwordSchool.WesternLongsword, UnarmedSchool.Nameless, true, MoveDirection.Neutral, true));
        Assert.Equal(CombatTechniqueKind.KoteUchi,
            CounterSystem.SelectRiposteTechnique(SwordSchool.EasternKenjutsu, UnarmedSchool.Nameless, true, MoveDirection.Neutral, false));
        Assert.Equal(CombatTechniqueKind.Tsuki,
            CounterSystem.SelectRiposteTechnique(SwordSchool.EasternKenjutsu, UnarmedSchool.Nameless, true, MoveDirection.Forward, false));
        Assert.Equal(CombatTechniqueKind.ElbowSlash,
            CounterSystem.SelectRiposteTechnique(SwordSchool.Nameless, UnarmedSchool.BoxingMuayThai, false, MoveDirection.Forward, false));
    }

    [Fact]
    public void ProceduralHairCardMesh_BuildsCurvedSkinnedRibbonsForHumanAndCreature()
    {
        var protos = CreatureMeshTests.Loaded.Value;
        var woolly = protos.TryIndex<CreaturePrototype>("WoollyCrawler")!;
        var bodyMesh = CreatureMesh.Build(woolly, protos, _ => throw new InvalidOperationException(), out _);

        foreach (var preset in new[] { HairCardPreset.ShortHair, HairCardPreset.ShaggyHair, HairCardPreset.LongHair, HairCardPreset.Beard, HairCardPreset.Mane, HairCardPreset.WolfRuff, HairCardPreset.TailPlume })
        {
            var hair = CreatureHair.FromPreset(preset)!;
            var mesh = ProceduralHairCardMesh.Build(hair, bodyMesh);
            Assert.NotNull(mesh);
            Assert.True(mesh!.Vertices.Length > 100, $"Expected hair card vertices for {preset}");
            Assert.True(mesh.Indices.Length > 200, $"Expected hair card triangles for {preset}");
            Assert.All(mesh.Vertices, v =>
            {
                Assert.True(float.IsFinite(v.Position.X) && float.IsFinite(v.Position.Y) && float.IsFinite(v.Position.Z));
                Assert.True(v.BoneWeights.X + v.BoneWeights.Y + v.BoneWeights.Z + v.BoneWeights.W > 0.5f);
            });
        }
    }
}
