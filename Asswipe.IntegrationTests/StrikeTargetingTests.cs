using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Combat;
using System.Numerics;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Runs the strike targeting scenario once for all the strike targeting tests.</summary>
public sealed class StrikeTargetingRun
{
    public readonly ScenarioRun Run = new("strike-targeting", ScenarioRun.Timeout(8));
}

/// <summary>
/// Targeted strikes in the real game (Arena): picks by distance, then band (one band away, then two), drawn from the
/// shared random so the same seed replays the same picks; and a strike pose's captured limbs (a two-handed clap) all
/// converge on the vital spot plus their offsets and all land the blow.
/// </summary>
[Trait("Category", "Integration")]
public sealed class StrikeTargetingTests : IClassFixture<StrikeTargetingRun>
{
    private readonly ScenarioRun _run;
    public StrikeTargetingTests(StrikeTargetingRun fixture) => _run = fixture.Run;

    [Fact] public void ArenaLoadsWithAFoe() { _run.Assert("arena"); _run.Assert("foe"); _run.Assert("fists"); _run.Assert("jab"); }

    [Fact] public void DrawsOnlyFromTheBandWanted() { _run.Assert("pick.mid"); _run.Assert("pick.high"); _run.Assert("pick.low"); }

    [Fact] public void FallsBackOneBandThenTwo() { _run.Assert("pick.one-band-away"); _run.Assert("pick.one-before-two"); _run.Assert("pick.two-bands-away"); }

    [Fact] public void SameSeedReplaysThePicks() => _run.Assert("random.replays");

    [Fact] public void DistanceComesBeforeHeight() { _run.Assert("pick.distance-first"); _run.Assert("pick.distance-far"); }

    [Fact] public void APressThrowsTheStrikeOfItsBand() => _run.Assert("press.clap");

    [Fact] public void NoBandAskedPicksTheClosestVitalsBand() { _run.Assert("closest.band"); _run.Assert("closest.follows-body"); }

    [Fact] public void NoBandAskedAimsAtTheClosestVital() => _run.Assert("closest.spot");

    [Fact] public void AskedBandSkipsTheClosestVital() => _run.Assert("closest.only-when-unasked");

    [Fact] public void StrikePoseAimsAtTheBandsVitalSpot() => _run.Assert("aim.spot");

    [Fact] public void EveryCapturedLimbConvergesOnTheSpot() => _run.Assert("aim.both-hands");

    [Fact] public void EveryCapturedLimbLandsTheBlow() => _run.Assert("sweep.both-hands");

    [Fact] public void SweepsAreRecordedForTheOverlay() => _run.Assert("sweep.recorded");

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

/// <summary>The shared random, the band pick and the editor's strike capture on their own (no game).</summary>
public sealed class TargetBandsTests
{
    private static int Pick(AttackHeight[] pool, AttackHeight want, ref SharedRandom r, out AttackHeight used) =>
        TargetBands.PickRandom(pool, x => x, null, want, ref r, out used);

    [Fact]
    public void SharedRandomReplaysFromItsSeed()
    {
        var a = new SharedRandom(42); var b = new SharedRandom(42); var c = new SharedRandom(43);
        var sa = Enumerable.Range(0, 32).Select(_ => a.Range(10)).ToArray();
        var sb = Enumerable.Range(0, 32).Select(_ => b.Range(10)).ToArray();
        var sc = Enumerable.Range(0, 32).Select(_ => c.Range(10)).ToArray();
        Assert.Equal(sa, sb);
        Assert.NotEqual(sa, sc);
        Assert.Equal(32u, a.Draws);
        Assert.All(sa, v => Assert.InRange(v, 0, 9));
        var resumed = new SharedRandom(42, 16);
        Assert.Equal(sa.Skip(16), Enumerable.Range(0, 16).Select(_ => resumed.Range(10)));
    }

    [Fact]
    public void PicksTheWantedBandThenOneAwayThenTwo()
    {
        var r = new SharedRandom(7);
        var pool = new[] { AttackHeight.High, AttackHeight.Low, AttackHeight.Mid, AttackHeight.Mid };
        var seen = new HashSet<int>();
        for (int k = 0; k < 40; k++) { seen.Add(Pick(pool, AttackHeight.Mid, ref r, out var used)); Assert.Equal(AttackHeight.Mid, used); }
        Assert.Equal(new HashSet<int> { 2, 3 }, seen);

        seen.Clear();
        var noMid = new[] { AttackHeight.High, AttackHeight.Low };
        for (int k = 0; k < 40; k++) seen.Add(Pick(noMid, AttackHeight.Mid, ref r, out _));
        Assert.Equal(new HashSet<int> { 0, 1 }, seen); // high and low are both one band from the middle

        Assert.Equal(1, Pick(new[] { AttackHeight.Low, AttackHeight.Mid }, AttackHeight.High, ref r, out var u1));
        Assert.Equal(AttackHeight.Mid, u1);
        Assert.Equal(0, Pick(new[] { AttackHeight.Low }, AttackHeight.High, ref r, out var u2));
        Assert.Equal(AttackHeight.Low, u2);
        Assert.Equal(-1, Pick(Array.Empty<AttackHeight>(), AttackHeight.Mid, ref r, out _));
        Assert.Equal(-1, TargetBands.PickRandom(pool, x => x, _ => false, AttackHeight.Mid, ref r, out _));
    }

    [Fact]
    public void CaptureTakesTheLimbsInsideASphere()
    {
        var mid = StrikeZones.Point(AttackHeight.Mid, 0.9f);
        var high = StrikeZones.Point(AttackHeight.High, 0.9f);
        var bones = new (string, Vector3)[]
        {
            ("hand.L", mid + new Vector3(0.05f, 0.02f, 0f)),
            ("hand.R", mid + new Vector3(-0.05f, 0.02f, 0f)),
            ("head", high + new Vector3(0f, 0f, -0.6f)),      // far behind the high point: out
            ("spine", mid),                                   // not a striking bone
        };
        var strike = StrikeZones.Capture(bones, 0.9f);
        Assert.NotNull(strike);
        Assert.Equal(AttackHeight.Mid, strike!.Band);
        Assert.Equal(0.9f, strike.Distance);
        Assert.Equal(new[] { "hand.L", "hand.R" }, strike.Effectors.Select(e => e.Bone));
        Assert.Equal(0.05f, strike.Effectors[0].Offset.X, 3);
        Assert.Equal(0.02f, strike.Effectors[1].Offset.Y, 3);

        var headbutt = StrikeZones.Capture(new[] { ("head", high + new Vector3(0f, 0.03f, -0.05f)) }, 0.9f);
        Assert.Equal(AttackHeight.High, headbutt!.Band);
        Assert.Equal("head", headbutt.Effectors.Single().Bone);

        Assert.Null(StrikeZones.Capture(new[] { ("hand.L", new Vector3(0.3f, 1f, 0f)) }));

        // The points stand out at the strike distance: a fist 1.1 m out is in the middle sphere only for a 1.1 m strike.
        var far = new[] { ("hand.R", new Vector3(0f, StrikeZones.MidHeight, 1.1f)) };
        Assert.Null(StrikeZones.Capture(far));
        var atDistance = StrikeZones.Capture(far, 1.1f);
        Assert.Equal(AttackHeight.Mid, atDistance!.Band);
        Assert.Equal(0f, atDistance.Effectors.Single().Offset.Length(), 3);
    }

    [Fact]
    public void AWeaponTipLandsTheBlowNotTheHand()
    {
        var mid = StrikeZones.Point(AttackHeight.Mid, 0.9f);
        // A hand 0.75 m behind the point holds a sword whose tip is in the sphere: the hand alone would be out of it.
        var hand = mid + new Vector3(0f, 0f, -0.75f);
        var tips = new Dictionary<string, Vector3> { ["hand.R"] = mid + new Vector3(0.02f, 0f, 0f) };
        Assert.Null(StrikeZones.Capture(new[] { ("hand.R", hand) }, 0.9f));
        var strike = StrikeZones.Capture(new[] { ("hand.R", hand) }, 0.9f, tips);
        Assert.NotNull(strike);
        var fx = strike!.Effectors.Single();
        Assert.Equal(0.02f, fx.Offset.X, 3);
        Assert.Equal(0f, fx.Offset.Z, 3);
        Assert.Equal(0.75f, fx.Tip.Z, 3);
        // A bare fist stores no tip.
        Assert.Equal(Vector3.Zero, StrikeZones.Capture(new[] { ("hand.R", mid) }, 0.9f)!.Effectors.Single().Tip);
    }

    [Fact]
    public void MeleeLengthComesFromTheEdgeSocketOrRails()
    {
        var sword = new WeaponDefinitionPrototype();
        sword.Function.Kind = WeaponKind.Blade;
        sword.Sockets.Add(new WeaponSocketDefinition { Kind = WeaponSocketKind.Grip });
        sword.Sockets.Add(new WeaponSocketDefinition { Kind = WeaponSocketKind.Edge, Position = new Vector3(0f, 0f, 0.75f) });
        Assert.Equal(0.75f, sword.MeleeLength(), 3);

        var staff = new WeaponDefinitionPrototype();
        staff.Function.Kind = WeaponKind.Blunt;
        staff.BlockRails.Add(new WeaponBlockRail { Start = new Vector3(0f, 0f, 0.1f), End = new Vector3(0f, 0f, 1.2f) });
        Assert.Equal(1.2f, staff.MeleeLength(), 3);

        var gun = new WeaponDefinitionPrototype();
        gun.Function.Kind = WeaponKind.Firearm;
        gun.Sockets.Add(new WeaponSocketDefinition { Kind = WeaponSocketKind.Edge, Position = new Vector3(0f, 0f, 0.3f) });
        Assert.Equal(0f, gun.MeleeLength());
    }
}
