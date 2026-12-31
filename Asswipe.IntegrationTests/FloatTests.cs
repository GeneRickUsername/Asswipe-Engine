using System.Numerics;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Movement;
using Asswipe.Shared.Data.Space;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Bodies where nothing pulls.</summary>
public sealed class FloatTests
{
    private const float Gyration = 0.45f;

    [Fact]
    public void AHitOffItsMiddleTurnsABody()
    {
        var hit = default(FloatMotion).Pushed(new Vector3(0, 0.35f, 0), new Vector3(0, 0, 1), Gyration);
        Assert.Equal(Vector3.UnitZ, hit.Velocity);
        Assert.True(hit.Spin.X > 1f); // head first
        Assert.Equal(Vector3.Zero, default(FloatMotion).Pushed(Vector3.Zero, Vector3.UnitZ, Gyration).Spin);
    }

    [Fact]
    public void ABumpNeverAddsSpeedAndTakesThePointOffTheWall()
    {
        var random = new Random(4);
        for (int i = 0; i < 500; i++)
        {
            Vector3 Any(float size) => new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * size;
            var before = new FloatMotion(Any(10f), Any(6f));
            Vector3 at = Any(1.6f), normal = Vector3.Normalize(Any(1f));
            var after = before.Bounced(at, normal, 0.2f, Gyration);
            float Energy(FloatMotion m) => m.Velocity.LengthSquared() + m.Spin.LengthSquared() * Gyration * Gyration;
            Assert.True(Energy(after) <= Energy(before) + 1e-3f);
            Assert.True(Vector3.Dot(after.At(at), normal) >= -1e-3f);
        }
    }

    [Fact]
    public void HandsStopATumbleABitAtATime()
    {
        var motion = new FloatMotion(new Vector3(3, 0, 0), new Vector3(0, 2, 0));
        motion = motion.Held(Vector3.Zero, 1f, 0.5f);
        Assert.Equal(new FloatMotion(new Vector3(2, 0, 0), new Vector3(0, 1.5f, 0)), motion);
        for (int i = 0; i < 5; i++) motion = motion.Held(Vector3.Zero, 1f, 0.5f);
        Assert.Equal(default, motion);
    }

    [Fact]
    public void EnginesDontThrowAnyoneFasterThanTheyMay()
    {
        var map = new SpaceMap(8000);
        map.Add(1);
        map.Move(1, new TurningFrame(new Vector3(0, 0, -9.81f), default, 1f, 15f));
        var (field, at) = (new GravityField { Spaces = map }, map.Middle(1));
        Assert.Equal(1f, field.At(at, new Vector3(0, 0, 14)).Z, 1e-3f);
        Assert.Equal(Vector3.Zero, field.At(at, new Vector3(0, 0, 16)));
        Assert.Equal(1f, field.At(at, new Vector3(0, 0, -30)).Z, 1e-3f); // slows down what comes the other way
        Assert.Equal(Vector3.Zero, field.At(default, new Vector3(0, -90, 0))); // another space
    }
}

/// <summary>Floating in the running game.</summary>
public sealed class FloatPlayTests(FloatRun fixture) : IClassFixture<FloatRun>
{
    [Fact] public void WithoutGravityOneFloats() { fixture.Run.Assert("load"); fixture.Run.Assert("still"); }

    [Fact] public void AJumpGoesStraightOnUntilTheCeiling() { fixture.Run.Assert("leap"); fixture.Run.Assert("bump"); }

    [Fact] public void AHitTurnsThemAndHandsStopThem() { fixture.Run.Assert("tumble"); fixture.Run.Assert("hold"); }

    [Fact] public void MagneticBootsWalkRoundAnEdge() { fixture.Run.Assert("boots"); fixture.Run.Assert("boots.off"); }

    [Fact] public void ABodyComesRoundAgain() => fixture.Run.Assert("wake");

    [Fact] public void GravityPutsThemOnTheirFeet() => fixture.Run.Assert("land");
}

public sealed class FloatRun
{
    public readonly ScenarioRun Run = new("float", ScenarioRun.Timeout(8));
}

/// <summary>Attacks and blocks while floating: the body has to go where their poses put it.</summary>
[Trait("Category", "Integration")]
[Collection("Game")]
public sealed class FloatStrikeTests(FloatStrikeRun fixture) : IClassFixture<FloatStrikeRun>
{
    [Fact] public void PunchesReachOut() { fixture.Run.Assert("load"); fixture.Run.Assert("punch"); }

    [Fact] public void KicksReachOut() => fixture.Run.Assert("kick");

    [Fact] public void WeaponsSwing() => fixture.Run.Assert("sword");

    [Fact] public void BlocksRaiseTheGuard() { fixture.Run.Assert("block"); fixture.Run.Assert("sword.block"); }

    [Fact] public void BlockingIsAutomatic() => fixture.Run.Assert("block.auto");

    [Fact] public void HoldingOnDoesntBlock() { fixture.Run.Assert("block.grab"); fixture.Run.Assert("sword.block.grab"); }

    [Fact] public void TheyLand() { fixture.Run.Assert("punch.hits"); fixture.Run.Assert("sword.hits"); }

    [Fact] public void TheBodyFloatsOnAfterwards() { foreach (string move in new[] { "block", "punch", "kick", "sword.block", "sword" }) fixture.Run.Assert(move + ".back"); }
}

public sealed class FloatStrikeRun
{
    public readonly ScenarioRun Run = new("float-strikes", ScenarioRun.Timeout(6));
}
