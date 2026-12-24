using System.Numerics;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Xunit;
using static Asswipe.IntegrationTests.LayerTests;

namespace Asswipe.IntegrationTests;

/// <summary>Armor in front of the layers of a body, cutting limbs off, and the shell of the bug, all with the shipped numbers.</summary>
public sealed class ArmorLayerTests
{
    private static readonly Vector3 Way = -Vector3.UnitZ;

    private static ArmorStackEntry Plate(float integrity, params (string Material, float Mm)[] layers) =>
        new(new ArmorPlateDefinition { Layers = [.. layers.Select(l => new ArmorLayerDefinition { Material = l.Material, ThicknessMm = l.Mm })] }, integrity);

    private static DamageResult Hit(DamageInput input, string kind, ArmorStackEntry plate, uint seed = 1, Vector3? normal = null)
    {
        var dice = new SharedRandom(seed);
        return DamageModel.Resolve(input.WithDirection(Way), Protos.Index<DamagePrototype>(kind), normal ?? -Way, [plate], HitZone.Chest, Material,
            Formula.Value.ComputePenetrationMmSq, ref dice, layered: true);
    }

    private static DamageInput Preset(string name) => DamagePresets.TryGet(name, out var input) ? input : throw new ArgumentException(name);
    private static BodyPartPrototype Part(string id) => Protos.Index<BodyPartPrototype>(id);

    private static LayerResult Blow(string part, string kind, float damage, float[]? worn = null, Vector3 side = default)
    {
        var dice = new SharedRandom(1);
        return LayerModel.Blow(Part(part), worn ?? new float[Part(part).Layers.Count], Protos.Index<DamagePrototype>(kind), damage, ref dice, Material, side);
    }

    // ------------------------------------------------------------------ worn armor

    [Fact]
    public void ASwordOnABreastplateOnlyCrushes()
    {
        var bare = Hit(Preset("Sword"), "Hacking", Plate(1f, ("HardenedSteel", 3f)));
        var padded = Hit(Preset("Sword"), "Hacking", Plate(1f, ("HardenedSteel", 3f), ("Gambeson", 8f)));
        Assert.Equal((PenetrationOutcome.Stopped, WoundKind.Crushing), (bare.Outcome, bare.Wound));
        Assert.True(bare.Recoil >= 0.5f);
        Assert.InRange(bare.BodyDamage, 10f, 20f);
        Assert.InRange(padded.BodyDamage, 1f, bare.BodyDamage - 5f);
    }

    [Fact]
    public void AMaceGetsThroughSteelBetterThanASword()
    {
        var plate = Plate(1f, ("HardenedSteel", 3f), ("Gambeson", 8f));
        Assert.True(Hit(Preset("Mace"), "Crushing", plate).BodyDamage > 2f * Hit(Preset("Sword"), "Hacking", plate).BodyDamage);
    }

    [Fact]
    public void LeatherTakesTheEdgeOffAndAWornPlateLess()
    {
        var whole = Hit(Preset("Sword"), "Hacking", Plate(1f, ("Leather", 4f)));
        var worn = Hit(Preset("Sword"), "Hacking", Plate(0.5f, ("Leather", 4f)));
        Assert.Equal((PenetrationOutcome.Full, WoundKind.Hacking), (whole.Outcome, whole.Wound));
        Assert.Equal(40f - 2f - 4.8f, whole.BodyDamage, 0.01f);
        Assert.Equal(40f - 1f - 2.4f, worn.BodyDamage, 0.01f);
        Assert.True(whole.PlateWear[0] > 0f);
    }

    [Fact]
    public void ArmorThatStopsASlugCanLeaveABrokenRib()
    {
        var slug = Hit(Protos.Index<AmmoPrototype>("ShotgunSlug").ToInput(), "Piercing", Plate(1f, ("HardenedSteel", 8f)));
        Assert.True(slug.Outcome is PenetrationOutcome.Stopped or PenetrationOutcome.Partial && slug.Wound == WoundKind.Crushing, $"{slug}");
        float[] hurtRibs = [0f, 0f, 0f, 14f];
        Assert.NotEqual(0u, Blow("HumanChest", "Crushing", slug.BodyDamage, hurtRibs).Broke);
        var arrow = Hit(Protos.Index<AmmoPrototype>("Arrow").ToInput(), "Piercing", Plate(1f, ("HardenedSteel", 3f)));
        Assert.InRange(arrow.BodyDamage, 1f, 10f);
    }

    [Fact]
    public void ASteepShotStillSkipsOff()
    {
        var normal = Vector3.Normalize(new Vector3(0f, 3f, 1f));
        var hit = Hit(Protos.Index<AmmoPrototype>("Pistol9mm").ToInput(), "Piercing", Plate(1f, ("HardenedSteel", 3f)), normal: normal);
        Assert.Equal(PenetrationOutcome.Ricochet, hit.Outcome);
        Assert.True(Vector3.Dot(hit.Deflected, normal) > 0f);
        Assert.InRange(hit.BodyDamage, 0f, 2f);
    }

    [Fact]
    public void OnlyANarrowPointFindsTheGapsInMail()
    {
        var mail = Plate(1f, ("Mail", 2f));
        (mail.Plate.Layers[0].Porosity, mail.Plate.Layers[0].GapMm2) = (0.5f, 70f);
        int Through(string kind) => Enumerable.Range(1, 1000).Count(seed => Hit(Preset("Sword"), kind, mail, (uint)seed).BodyDamage == 40f);
        Assert.InRange(Through("Piercing"), 450, 550);
        Assert.Equal(0, Through("Hacking"));
        // The editor keeps the gaps.
        var profile = new ArmorProfilePrototype { ID = "Mail", Plates = [mail.Plate] };
        Assert.Contains("porosity: 0.5", ArmorAuthoring.ToYaml(ArmorAuthoring.Clone(profile)));
    }

    // ------------------------------------------------------------------ losing a limb

    /// <summary>The number of blows on the same spot until the limb is off, or 0.</summary>
    private static int BlowsUntilOff(string part, string kind, float damage)
    {
        var worn = new float[Part(part).Layers.Count];
        for (int n = 1; n <= 30; n++)
        {
            var hit = Blow(part, kind, damage, worn);
            if (hit.Severed) return n;
            for (int i = 0; i < worn.Length; i++) worn[i] += hit.Harm[i];
        }
        return 0;
    }

    [Fact]
    public void HackingTakesAnArmOrLegOffAndNothingElseDoes()
    {
        Assert.InRange(BlowsUntilOff("HumanUpperArm", "Hacking", 55f), 2, 3);
        Assert.InRange(BlowsUntilOff("HumanUpperArm", "Hacking", 40f), 3, 6);
        Assert.InRange(BlowsUntilOff("HumanThigh", "Hacking", 55f), 3, 8);
        // Light cuts have to work their way through the muscle first.
        Assert.InRange(BlowsUntilOff("HumanUpperArm", "Hacking", 15f), 8, 30);
        Assert.Equal(0, BlowsUntilOff("HumanUpperArm", "Crushing", 60f));
        Assert.Equal(0, BlowsUntilOff("HumanUpperArm", "Piercing", 60f));
        Assert.Equal(0, BlowsUntilOff("HumanChest", "Hacking", 80f));
        Assert.Equal(0, BlowsUntilOff("HumanHand", "Hacking", 80f));
    }

    [Fact]
    public void ABoneThatIsBareOnlyBecauseItWasCrushedNeedsTheRestCutOpen()
    {
        // The bone is all but gone, and this cut opens the skin and muscle on its way.
        Assert.True(Blow("HumanUpperArm", "Hacking", 55f, [0f, 0f, 0f, 22f]).Severed);
        // This one doesn't reach it.
        Assert.False(Blow("HumanUpperArm", "Hacking", 15f, [0f, 0f, 0f, 24f]).Severed);
    }

    // ------------------------------------------------------------------ bugs

    private static readonly Vector3 Back = -Vector3.UnitZ, Belly = Vector3.UnitZ;

    [Fact]
    public void TheShellOfABugIsOnItsBack()
    {
        var back = Blow("BugChest", "Hacking", 40f, side: Back);
        var belly = Blow("BugChest", "Hacking", 40f, side: Belly);
        Assert.True(back.Harm[0] > 15f && belly.Harm[0] == 0f);
        Assert.True(belly.Reaching("Heart") > 3f * back.Reaching("Heart"));
        Assert.True(back.Felt < 0.5f && belly.Felt == 1f);
        Assert.False(back.Held);
        // What doesn't get through the shell is only a knock.
        var knock = Blow("BugChest", "Hacking", 20f, side: Back);
        Assert.True(knock.Held && knock.Harm[2] < 5f && !knock.Severed);
        // A cracked shell lets more through.
        Assert.True(Blow("BugChest", "Hacking", 40f, [60f, 0f, 0f], Back).Reaching("Heart") > back.Reaching("Heart"));
    }

    [Fact]
    public void ABugHasNoBoneAndLosesALegWithItsMuscle()
    {
        foreach (var part in Protos.EnumeratePrototypes<BodyPartPrototype>().Where(p => p.ID.StartsWith("Bug", StringComparison.Ordinal)))
        {
            Assert.DoesNotContain(part.Layers, l => l.Material.Id == "Bone");
            Assert.Equal("Chitin", part.Layers[0].Material.Id);
        }
        Assert.InRange(BlowsUntilOff("BugThigh", "Hacking", 55f), 3, 12);
    }

    [Fact]
    public void AShotMeetsTheShellOnTheWayInOrOut()
    {
        var input = Protos.Index<AmmoPrototype>("Pistol9mm").ToInput();
        LayerResult Shoot(Vector3 from, float speed)
        {
            var dice = new SharedRandom(1);
            return LayerModel.Shot(Part("BugChest"), new float[3], input.Shot with { Ammo = input.Ammo, Speed = speed }, new LayerPath(120f, In: from, Out: -from),
                ref dice, Material, Formula.Value.ComputePenetrationMmSq);
        }
        var back = Shoot(Back, 360f);
        var belly = Shoot(Belly, 360f);
        Assert.True(back.Harm[0] > 0f && belly.Harm[0] > 0f && back.ExitSpeed < 360f, $"{back} / {belly}");
        // Too slow for the shell: it only knocks.
        var slow = Shoot(Back, 60f);
        Assert.True(slow.Held && slow.ExitSpeed == 0f && slow.Harm[1] + slow.Harm[2] < 5f, $"{slow}");
        Assert.True(Shoot(Belly, 60f) is { Held: false } soft && soft.Harm[1] > slow.Harm[1]);
        // Steep shots at the back skip off it.
        var shell = Part("BugChest").Layers[0];
        Assert.True(DamageModel.Skips(DamageType.Arrow, Protos.Index<AmmoPrototype>("Arrow").ToComponent(), 65f, 45f + shell.AngleDegrees, Material("Chitin")!, shell.Mm, Formula.Value.ComputePenetrationMmSq));
        Assert.False(DamageModel.Skips(DamageType.Ballistic, input.Ammo, 360f, 80f, Material("Skin")!, 2f, Formula.Value.ComputePenetrationMmSq));
    }
}
