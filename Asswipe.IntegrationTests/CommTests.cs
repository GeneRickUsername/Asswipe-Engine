using Arch.Core;
using Asswipe.Shared.Data.Audio;
using Asswipe.Shared.Prototypes.Audio;
using LiteNetLib.Utils;
using Asswipe.Shared.Network.Messages;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Who hears whom through comm units.</summary>
public sealed class CommTests
{
    private static readonly Vector3D<double> Ship = new(8000, 0, 0), Planet = new(0, 8000, 0);

    private readonly CommNet _net = new();
    private readonly List<CommUnit> _saying = [];
    private readonly World _world = World.Create();

    private Entity Unit(Vector3D<double> at, int channel, string star = "", bool worn = false)
    {
        var holder = _world.Create();
        _net.Add(new CommUnit(holder, worn, at, channel, 3f, 40f, star));
        return holder;
    }

    private Entity[] Say(Vector3D<double> from, Entity speaker = default, bool air = true)
    {
        _net.Answering(speaker, at => air ? (at - from).Length : double.PositiveInfinity, _saying);
        return _saying.Select(u => u.Holder).ToArray();
    }

    private bool Hears(Vector3D<double> at) => CommNet.Nearest(_saying, Entity.Null, unit => (unit - at).Length, 10f) != null;

    [Fact]
    public void AVoiceReachesOnlyThoseNearAUnitOnTheSameChannel()
    {
        Unit(default, 2);
        var there = Unit(Ship, 2);
        Unit(Planet, 3);
        Assert.Equal([there], Say(new(2, 0, 0)));
        Assert.True(Hears(Ship + new Vector3D<double>(20, 0, 0)));
        Assert.False(Hears(Ship + new Vector3D<double>(60, 0, 0)));
        Assert.False(Hears(Planet));
        Assert.Empty(Say(new(5, 0, 0)));
    }

    [Fact]
    public void AUnitThatIsOffSaysAndHearsNothing()
    {
        Unit(default, 0);
        Unit(Ship, 0);
        Assert.Empty(_net.Units);
        Assert.Empty(Say(default));
    }

    [Fact]
    public void UnitsThatHeardItThemselvesDontHowl()
    {
        Unit(default, 1);
        Unit(new(2, 0, 0), 1);
        Assert.Empty(Say(new(1, 0, 0)));
    }

    [Fact]
    public void WithoutAirOnlyTheOneWhoWearsAUnitIsHeard()
    {
        var suit = Unit(default, 1, worn: true);
        var there = Unit(Ship, 1);
        Assert.Equal([there], Say(default, suit, air: false));
        Assert.Empty(Say(default, _world.Create(), air: false));
        Assert.Equal([suit], Say(Ship));
        Assert.NotNull(CommNet.Nearest(_saying, suit, _ => double.PositiveInfinity, 0f));
        Assert.Null(CommNet.Nearest(_saying, there, _ => double.PositiveInfinity, 0f));
    }

    [Fact]
    public void AnotherStarNeedsAWormhole()
    {
        Unit(default, 1, "Sol");
        var far = Unit(Ship, 1, "Kepler");
        var nowhere = Unit(Planet, 1);
        Assert.Equal([nowhere], Say(default));
        _net.Join("Sol", "Vega");
        Assert.Equal([nowhere], Say(default));
        _net.Join("Kepler", "Vega");
        Assert.Equal([far, nowhere], Say(default));
    }

    [Fact]
    public void ThinAirIsQuietAndVacuumIsSilent()
    {
        var rules = new CommRulesPrototype();
        Assert.Equal(1f, rules.Share(101f, 60f));
        Assert.Equal(0.5f, rules.Share(101f, 10f), 1e-4f);
        Assert.Equal(0f, rules.Share(0f, 101f));
    }

    [Fact]
    public void WhereItComesFromSurvivesTheWire()
    {
        var writer = new NetDataWriter();
        new HeardVoiceMessage { Speaker = 4, BodyNetId = 7, Comm = 40f, Last = true, Data = [1] }.Serialize(writer);
        var read = new HeardVoiceMessage();
        read.Deserialize(new NetDataReader(writer.CopyData()));
        Assert.Equal((4, 7u, 40f, true, 1), (read.Speaker, read.BodyNetId, read.Comm, read.Last, read.Data.Length));
    }
}

/// <summary>Comm units in the running game.</summary>
public sealed class CommPlayTests(CommRun fixture) : IClassFixture<CommRun>
{
    [Fact] public void TheConsolesReachEachOther() { fixture.Run.Assert("load"); fixture.Run.Assert("console"); fixture.Run.Assert("channel"); }

    [Fact] public void AHeadsetGoesAlong() => fixture.Run.Assert("headset");

    [Fact] public void AVacuumIsSilent() => fixture.Run.Assert("vacuum");
}

public sealed class CommRun
{
    public readonly ScenarioRun Run = new("comm", ScenarioRun.Timeout(4));
}
