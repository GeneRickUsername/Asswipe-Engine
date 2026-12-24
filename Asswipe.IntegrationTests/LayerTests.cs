using System.Numerics;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.Weapons;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Hits going through the layers of the shipped human: blows, shots, gaps, and what hurt layers do to a limb.</summary>
public sealed class LayerTests
{
    private static readonly Lazy<PrototypeManager> Loaded = new(() =>
    {
        var protos = new Core().PrototypeManager;
        foreach (string folder in new[] { "Body", "Combat", "Ragdolls", "Armor" })
            protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", folder));
        return protos;
    });

    internal static PrototypeManager Protos => Loaded.Value;
    internal static LayerMaterialPrototype? Material(string id) => Protos.TryIndex<LayerMaterialPrototype>(id);
    private static BodyPartPrototype Part(string id) => Protos.Index<BodyPartPrototype>(id);
    internal static readonly Lazy<BallisticPenetrationCalculatorSystem> Formula = new(() => { _ = Protos; return new(); });

    private static LayerResult Blow(string part, string kind, float damage, uint seed = 1, float[]? worn = null)
    {
        var dice = new SharedRandom(seed);
        return LayerModel.Blow(Part(part), worn ?? new float[Part(part).Layers.Count], Protos.Index<DamagePrototype>(kind), damage, ref dice, Material);
    }

    private static LayerResult Shoot(string part, string ammo, LayerPath path, uint seed = 1)
    {
        var input = Protos.Index<AmmoPrototype>(ammo).ToInput();
        var dice = new SharedRandom(seed);
        return LayerModel.Shot(Part(part), new float[Part(part).Layers.Count], input.Shot with { Ammo = input.Ammo, Speed = input.VelocityMps }, path,
            ref dice, Material, Formula.Value.ComputePenetrationMmSq);
    }

    /// <summary>The number of seeds out of 1000 for which something happens.</summary>
    private static int Of1000(Func<uint, bool> happens) => Enumerable.Range(1, 1000).Count(seed => happens((uint)seed));

    [Theory]
    [InlineData("Hacking", 40f, 3f, 1.8f, 21f, 4.2f)]
    [InlineData("Crushing", 40f, 0.5f, 1.8f, 10.5f, 16.2f)]
    [InlineData("Piercing", 25f, 2f, 1.2f, 8.75f, 4.05f)]
    [InlineData("Crushing", 10f, 0.5f, 1.8f, 2.7f, 0f)]
    public void ABlowWorksItsWayIn(string kind, float damage, float skin, float connective, float muscle, float bone)
    {
        var hit = Blow("HumanUpperArm", kind, damage);
        float[] expected = [skin, connective, muscle, bone];
        for (int i = 0; i < 4; i++) Assert.Equal(expected[i], hit.Harm[i], 0.01f);
        Assert.Equal(damage == 40f && kind == "Crushing", hit.Broke == 1u << 3);
        Assert.Equal(0f, hit.Inside);
    }

    [Fact]
    public void AWornLayerResistsAndTakesLess()
    {
        var whole = Blow("HumanUpperArm", "Hacking", 40f);
        var worn = Blow("HumanUpperArm", "Hacking", 40f, worn: [20f, 10f, 60f, 0f]);
        Assert.Equal(0f, worn.Harm[0]);
        Assert.Equal(0.9f, worn.Harm[1], 0.01f);
        Assert.Equal(0f, worn.Harm[2]);
        Assert.Equal(19.5f, worn.Harm[3], 0.01f);
        Assert.True(worn.Harm[3] > whole.Harm[3]);
        Assert.NotEqual(0u, worn.Broke);
        // Never more than there is left.
        Assert.Equal(25f, Blow("HumanUpperArm", "Crushing", 500f).Harm[3], 0.01f);
    }

    [Fact]
    public void OnlyAHitNoBiggerThanAGapCanSlipThroughTheRibs()
    {
        Assert.InRange(Of1000(seed => Blow("HumanChest", "Piercing", 25f, seed).Harm[3] == 0f), 350, 450);
        Assert.Equal(0, Of1000(seed => Blow("HumanChest", "Hacking", 60f, seed).Harm[3] == 0f));
        Assert.Equal(0, Of1000(seed => Blow("HumanChest", "Crushing", 60f, seed).Harm[3] == 0f));
        // Whoever slips through gets to the heart, and the same dice give the same hit.
        var hits = Enumerable.Range(1, 50).Select(seed => Blow("HumanChest", "Piercing", 25f, (uint)seed)).ToList();
        Assert.True(hits.Where(h => h.Harm[3] == 0f).Min(h => h.Reaching("Heart")) > hits.Where(h => h.Harm[3] > 0f).Max(h => h.Reaching("Heart")));
        Assert.Equal(Blow("HumanChest", "Piercing", 25f, 7).Harm, Blow("HumanChest", "Piercing", 25f, 7).Harm);
    }

    [Fact]
    public void ThePunchStaysOutsideAndTheSwordGetsIntoTheHead()
    {
        Assert.Equal(0f, Blow("HumanChest", "Crushing", 10f).Reaching("Heart"));
        Assert.Equal(0f, Blow("HumanHead", "Crushing", 10f).Reaching("Brain"));
        Assert.True(Blow("HumanHead", "Hacking", 40f).Reaching("Brain") > 30f);
    }

    /// <summary>The 9 mm of the design: in through a rib, through the lung, and out through another.</summary>
    [Fact]
    public void APistolBulletGoesThroughTheChest()
    {
        var path = new LayerPath(107f);
        var ribs = Enumerable.Range(1, 200).Select(seed => Shoot("HumanChest", "Pistol9mm", path, (uint)seed)).ToList();
        var both = ribs.MinBy(h => h.ExitSpeed)!;
        Assert.InRange(both.ExitSpeed, 1f, 100f);
        Assert.InRange(both.Harm[3], 15f, 22f);
        Assert.NotEqual(0u, both.Broke);
        Assert.InRange(both.Inside, 6f, 10f);
        var between = ribs.MaxBy(h => h.ExitSpeed)!;
        Assert.Equal(0f, between.Harm[3]);
        Assert.True(between.ExitSpeed > 200f);
    }

    [Fact]
    public void AShotPastTheMiddleOfALimbMissesTheBone()
    {
        Assert.True(Shoot("HumanUpperArm", "Pistol9mm", new LayerPath(56f)).Harm[3] > 5f);
        var beside = Shoot("HumanUpperArm", "Pistol9mm", new LayerPath(56f, 20f));
        Assert.Equal(0f, beside.Harm[3]);
        Assert.True(beside.Harm[2] > 3f && beside.ExitSpeed > 200f);
        // It only grazes the skin.
        var graze = Shoot("HumanUpperArm", "Pistol9mm", new LayerPath(56f, 55f));
        Assert.True(graze.Harm[0] > 0f && graze.Harm[1] == 0f);
    }

    [Theory]
    [InlineData("Pistol9mm")]
    [InlineData("Rifle556")]
    [InlineData("Rifle762x39")]
    [InlineData("ShotgunSlug")]
    [InlineData("Arrow")]
    [InlineData("CrossbowBolt")]
    public void EveryShotHurts(string ammo)
    {
        var chest = Shoot("HumanChest", ammo, new LayerPath(107f), 3);
        Assert.InRange(chest.Total, 15f, 160f);
        Assert.True(float.IsFinite(chest.ExitSpeed) && chest.ExitSpeed < Protos.Index<AmmoPrototype>(ammo).MuzzleVelocityMps);
        if (ammo is not ("Arrow" or "CrossbowBolt")) Assert.True(Shoot("HumanHead", ammo, new LayerPath(117f)).Reaching("Brain") > 25f);
    }

    [Fact]
    public void TheWayThroughAShapeIsMeasuredFromWhereItIsHit()
    {
        var arm = new BoneColliderDefinition { Shape = ColliderShapeKind.Capsule, Radius = 0.056f, Length = 0.22f };
        var pose = new ColliderPose(new Vector3D<double>(5000, 2, -7000), Quaternion.Identity);
        LayerPath At(BoneColliderDefinition shape, string part, Vector3 point, Vector3 way) =>
            LayerModel.PathThrough(Part(part), shape, pose, pose.Center + new Vector3D<double>(point.X, point.Y, point.Z), Vector3.Normalize(way));

        var middle = At(arm, "HumanUpperArm", new(0f, 0.05f, 0.056f), -Vector3.UnitZ);
        Assert.Equal((56f, 0f, 1f), (middle.RadiusMm, MathF.Round(middle.MissMm, 2), middle.Slant));
        var beside = At(arm, "HumanUpperArm", new(0.03f, 0f, MathF.Sqrt(0.056f * 0.056f - 0.03f * 0.03f)), -Vector3.UnitZ);
        Assert.Equal(30f, beside.MissMm, 0.1f);
        Assert.Equal(MathF.Sqrt(2f), At(arm, "HumanUpperArm", new(0f, 0f, 0.056f), new(0f, 1f, -1f)).Slant, 0.01f);

        var chest = new BoneColliderDefinition { Shape = ColliderShapeKind.Box, Size = new(0.38f, 0.27f, 0.24f) };
        Assert.Equal(120f, At(chest, "HumanChest", new(0f, 0f, 0.12f), -Vector3.UnitZ).RadiusMm, 0.1f);
        Assert.Equal(190f, At(chest, "HumanChest", new(0.19f, 0f, 0f), -Vector3.UnitX).RadiusMm, 0.1f);
        // Through a corner there is hardly any chest.
        Assert.InRange(At(chest, "HumanChest", new(0.18f, 0f, 0.12f), new(1f, 0f, -1f)).RadiusMm, 5f, 10f);
    }

    // ------------------------------------------------------------------ what it does to a limb

    private static Wound Wounded(WoundList list, string bone, Limb limb, params float[] harm)
    {
        float sum = harm.Sum();
        return list.Add(new WoundPrototype { ID = "Cut", Open = true }, bone, limb, sum, Part("HumanForearm"), [.. harm.Select(h => h / sum)]);
    }

    [Fact]
    public void ALimbIsAsWeakAsItsMuscleAndUselessWithABrokenBone()
    {
        var list = new WoundList(new WoundHealingPrototype(), null, Material);
        Wounded(list, "forearm.L", Limb.ArmL, 3f, 2f, 10f, 0f);
        Assert.Equal(10f / 50f, list.Lost(Limb.ArmL, 60f, Material), 1e-3f);
        Assert.Equal(0f, list.Lost(Limb.ArmR, 60f, Material));
        Wounded(list, "forearm.L", Limb.ArmL, 0f, 0f, 5f, 10f);
        Assert.Equal(15f / 50f, list.Lost(Limb.ArmL, 60f, Material), 1e-3f);
        var harm = new float[4];
        list.AddHarm("forearm.L", harm);
        Assert.Equal([3f, 2f, 15f, 10f], harm.Select(h => MathF.Round(h, 3)));
        var bone = Wounded(list, "forearm.L", Limb.ArmL, 0f, 0f, 0f, 2f);
        Assert.Equal(1f, list.Lost(Limb.ArmL, 60f, Material));
        // The layers heal with the wound.
        bone.Damage = 0.5f;
        Assert.True(list.Lost(Limb.ArmL, 60f, Material) < 1f);

        var state = new LimbConditionComponent { Layered = true, Lost = new Vector4(0f, 1f, 0.25f, 0f) };
        Assert.Equal(1f, state.Function(Limb.ArmL));
        Assert.Equal(state.MinFunction, state.Function(Limb.ArmR), 1e-4f);
        Assert.InRange(state.Function(Limb.LegL), 0.5f, 0.6f);
    }

    [Fact]
    public void MergedWoundsKeepTheHarmInEachLayer()
    {
        var list = new WoundList(new WoundHealingPrototype { Most = 1 }, null, Material);
        Wounded(list, "forearm.L", Limb.ArmL, 1f, 2f, 3f, 4f);
        Wounded(list, "forearm.L", Limb.ArmL, 2f, 0f, 6f, 0f);
        var harm = new float[4];
        list.AddHarm("forearm.L", harm);
        Assert.Single(list.All);
        Assert.Equal([3f, 2f, 9f, 4f], harm.Select(h => MathF.Round(h, 3)));
        list.Add(new WoundPrototype { ID = "Cut", Open = true }, "forearm.L", Limb.ArmL, 6f);
        Array.Clear(harm);
        list.AddHarm("forearm.L", harm);
        Assert.Equal([3f, 2f, 9f, 4f], harm.Select(h => MathF.Round(h, 3)));
        Assert.Equal(24f, list.Damage(Limb.ArmL), 1e-3f);
    }

    // ------------------------------------------------------------------ the data

    [Fact]
    public void AKindOfDamageNeedsNoCode()
    {
        var folder = Directory.CreateTempSubdirectory("damage");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "Saw.yml"), """
                - type: damage
                  id: Sawing
                  name: sawing
                  wound: Hacking
                  bleeds: 2
                - type: layerMaterial
                  id: Wood
                  resist: { Sawing: 3 }
                  takes: { Sawing: 2 }
                - type: bodyPart
                  id: Leg
                  layers: [ { material: Wood, mm: 4, integrity: 50 } ]
                """);
            var protos = new PrototypeManager(Arch.Core.World.Create(), new ComponentRegistry());
            protos.LoadPrototypesFromDirectory(folder.FullName);
            var kind = protos.Index<DamagePrototype>("Sawing");
            Assert.Equal((WoundKind.Hacking, 2f), (kind.Wound, kind.Bleeds));
            var dice = new SharedRandom(1);
            var leg = protos.Index<BodyPartPrototype>("Leg");
            Assert.Equal(7f, LayerModel.Blow(leg, new float[1], kind, 10f, ref dice, protos.TryIndex<LayerMaterialPrototype>).Harm[0]);
            Assert.Equal(0f, LayerModel.Blow(leg, new float[1], new DamagePrototype { ID = "Hacking" }, 10f, ref dice, protos.TryIndex<LayerMaterialPrototype>).Harm[0]);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void TheShippedPartsNameThingsThatExist()
    {
        var kinds = Protos.EnumeratePrototypes<DamagePrototype>().Select(d => d.ID).ToHashSet();
        foreach (var wound in Enum.GetNames<WoundKind>()) Assert.Contains(wound, kinds);
        foreach (var material in Protos.EnumeratePrototypes<LayerMaterialPrototype>())
        {
            Assert.True(material.StrengthMpa > 1f, material.ID);
            Assert.All(material.Resist.Keys.Concat(material.Takes.Keys), k => Assert.Contains(k, kinds));
        }
        foreach (var ammo in Protos.EnumeratePrototypes<AmmoPrototype>())
        {
            Assert.All(ammo.Harm.Keys, k => Assert.Contains(k, kinds));
            Assert.Equal(1f, ammo.Harm.Values.Sum(), 1e-3f);
        }
        foreach (var part in Protos.EnumeratePrototypes<BodyPartPrototype>())
        {
            Assert.NotEmpty(part.Layers);
            Assert.All(part.Layers, l => Assert.NotNull(Material(l.Material.Id!)));
        }
        foreach (var wound in Protos.EnumeratePrototypes<WoundPrototype>())
            if (wound.Breaks.IsValid) Assert.True(Material(wound.Breaks.Id!)!.BreaksBelow > 0f);

        // Every hit shape of the human and the bug has a part, and every organ is behind something.
        string human = Entity("HumanBody.yml");
        foreach (var (text, prefix) in new[] { (human, "Human"), (Entity(Path.Combine("Enemies", "BigBug.yml")), "Bug") })
        foreach (var body in Protos.Index<RagdollProfilePrototype>("PlayerRagdoll").Bodies)
        {
            var named = System.Text.RegularExpressions.Regex.Match(text, $@"^      {LimbConditionComponent.WithoutSide(body.Bone)}: ({prefix}\w+)", System.Text.RegularExpressions.RegexOptions.Multiline);
            Assert.True(named.Success, body.Bone);
            var part = Part(named.Groups[1].Value);
            if (!part.Inside.IsValid && body.Shape != ColliderShapeKind.Box) Assert.InRange(part.ThicknessMm, body.Radius * 1000f - 3f, body.Radius * 1000f + 3f);
        }
        var held = Protos.EnumeratePrototypes<BodyPartPrototype>().SelectMany(p => p.Layers).SelectMany(l => l.Holds).ToHashSet();
        foreach (System.Text.RegularExpressions.Match organ in System.Text.RegularExpressions.Regex.Matches(human, @"\{ id: (\w+), kind:")) Assert.Contains(organ.Groups[1].Value, held);

        static string Entity(string file) => File.ReadAllText(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Entities", file));
    }
}
