using Asswipe.Engine.Extensions;
using System.Numerics;
using Asswipe.Client.Audio.Acoustics;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Prototypes.Audio;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Where sound rays say a sound comes from, how loud and how muffled, in places simple enough to work out by hand.</summary>
public sealed class AcousticsTests
{
    private static readonly AcousticMaterialPrototype Hard = new() { Absorption = new Vector3(0.02f), Scattering = 0f, TransmissionLoss = new Vector3(20f, 35f, 50f), Thickness = 0.4f };
    private static readonly AcousticMaterialPrototype Rough = new() { Absorption = new Vector3(0.05f), Scattering = 0.6f };
    private static readonly AcousticMaterialPrototype Soft = new() { Absorption = new Vector3(0.6f), Scattering = 0.6f };

    private static SourceAcoustics Solve(BoxScene scene, Vector3 listener, Vector3 source, out ListenerFan fan)
    {
        var settings = new AcousticsPrototype();
        fan = new ListenerFan(settings);
        fan.Update(scene, listener);
        var result = new SourceAcoustics();
        var solver = new AcousticSolver(settings);
        solver.Solve(scene, fan, listener, source, 1f, 0f, result);
        for (int i = 0; i < 60; i++) // a couple of seconds of standing there, so the sampled part has settled
        {
            fan.Update(scene, listener);
            solver.Solve(scene, fan, listener, source, 1f, 1f / 30f, result);
        }
        return result;
    }

    private static AcousticPath Direct(SourceAcoustics s) => s.Paths.Single(p => p.Kind == AcousticPathKind.Direct);
    private static List<AcousticPath> Echoes(SourceAcoustics s) => s.Paths.Where(p => p.Kind == AcousticPathKind.Echo).ToList();

    [Fact]
    public void InTheOpenThereIsOnlyTheSoundItself()
    {
        var heard = Solve(new BoxScene(), Vector3.Zero, new Vector3(10f, 0f, 0f), out var fan);
        var path = Assert.Single(heard.Paths);
        Assert.False(heard.Occluded);
        Assert.Equal(10f, path.Length, 3);
        Assert.InRange(path.Gain.Y, 0.095f, 0.1f); // 1 / distance, less a little air
        Assert.True(path.Gain.Z < path.Gain.X);    // air takes the highs first
        Assert.Equal(Vector3.Zero, heard.Reverb);
        Assert.Equal(Vector3.Zero, fan.Room.DecayTime);
        Assert.Equal(1f, fan.Room.Openness);
    }

    [Fact]
    public void AWormholeIsHeardFromItsMouth()
    {
        var hole = new Wormhole(new WormholeEnd(new(10, 0, 0), Quaternion.Identity), new WormholeEnd(new(1000, 0, 0), Quaternion.Identity), 3.0);
        var settings = new AcousticsPrototype();
        SourceAcoustics Hear(BoxScene scene, Vector3 source)
        {
            var fan = new ListenerFan(settings);
            fan.Update(scene, Vector3.Zero);
            var result = new SourceAcoustics();
            new AcousticSolver(settings).Solve(scene, fan, Vector3.Zero, source, SoundRoute.Find([hole, hole.Back], default, source.ToDouble(), 1f), 1f, 0f, result);
            return result;
        }

        // 7 m to the mouth and 5 m past the other one sounds 35.3 m away, but arrives after 12 m.
        var path = Assert.Single(Hear(new BoxScene(), new Vector3(1000f, 0f, 8f)).Paths);
        Assert.InRange(path.Gain.X, 0.9f / 35.34f, 1f / 35.33f);
        Assert.Equal(12f, path.Length, 0.3f);
        Assert.True(path.Direction.X > 0.99f);

        // A wall on the other side muffles it, one on this side too.
        var behind = Hear(new BoxScene().Add(new Vector3(1000f, 0f, 5.5f), new Vector3(60f, 60f, 0.4f), Hard), new Vector3(1000f, 0f, 8f));
        Assert.True(behind.Occluded);
        Assert.InRange(Direct(behind).Gain.X / path.Gain.X, 0.09f, 0.12f);
        var before = Hear(new BoxScene().Add(new Vector3(4f, 0f, 0f), new Vector3(0.4f, 60f, 60f), Hard), new Vector3(1000f, 0f, 8f));
        Assert.InRange(Direct(before).Gain.X / path.Gain.X, 0.09f, 0.12f);
    }

    [Fact]
    public void AWallAnswersFromTheMirrorImage()
    {
        // The wall's face is at x = 20: a source at 5 has its image at 35.
        var scene = new BoxScene().Add(new Vector3(20.5f, 0f, 0f), new Vector3(1f, 60f, 60f), Hard);
        var heard = Solve(scene, Vector3.Zero, new Vector3(5f, 0f, 3f), out _);
        var echo = Assert.Single(Echoes(heard));
        Vector3 image = new(35f, 0f, 3f);
        Assert.Equal(image.Length(), echo.Length, 2);
        Assert.True(Vector3.Dot(echo.Direction, Vector3.Normalize(image)) > 0.9999f);
        Assert.InRange(echo.Gain.Y, 0.9f / image.Length(), 1f / image.Length());
        Assert.Equal(20f, echo.PointA.X, 2);
    }

    [Fact]
    public void AWallTooShortToReflectGivesNoEcho()
    {
        // In view, but the mirror point (z = 15) is off its end.
        var scene = new BoxScene().Add(new Vector3(20.5f, 0f, 0f), new Vector3(1f, 20f, 20f), Hard);
        Assert.Empty(Echoes(Solve(scene, Vector3.Zero, new Vector3(0f, 0f, 30f), out _)));
    }

    [Fact]
    public void TwoFacingWallsAlsoAnswerEachOther()
    {
        var scene = new BoxScene()
            .Add(new Vector3(10.5f, 0f, 0f), new Vector3(1f, 40f, 40f), Hard)
            .Add(new Vector3(-10.5f, 0f, 0f), new Vector3(1f, 40f, 40f), Hard);
        var heard = Solve(scene, Vector3.Zero, new Vector3(2f, 0f, 0f), out _);
        var lengths = Echoes(heard).Select(e => MathF.Round(e.Length, 1)).Order().ToArray();
        // One bounce: 20 - 2 and 20 + 2. Two: 40 + 2 and 40 - 2.
        Assert.Equal(new[] { 18f, 22f, 38f, 42f }, lengths);
    }

    [Fact]
    public void AWallInTheWayMufflesTheHighsMost()
    {
        var scene = new BoxScene().Add(new Vector3(5f, 0f, 0f), new Vector3(0.4f, 60f, 60f), Hard);
        var heard = Solve(scene, Vector3.Zero, new Vector3(10f, 0f, 0f), out _);
        var direct = Direct(heard);
        Assert.True(heard.Occluded);
        Assert.InRange(direct.Gain.X, 0.009f, 0.0101f); // 20 dB through the wall and 20 dB of distance
        Assert.True(direct.Gain.Z < direct.Gain.Y && direct.Gain.Y < direct.Gain.X);
    }

    [Fact]
    public void AThickerWallLetsLessThrough()
    {
        float Through(float thickness) => Direct(Solve(new BoxScene().Add(new Vector3(5f, 0f, 0f), new Vector3(thickness, 60f, 60f), Hard),
            Vector3.Zero, new Vector3(10f, 0f, 0f), out _)).Gain.X;
        Assert.InRange(Through(0.8f) / Through(0.4f), 0.49f, 0.51f); // twice the wall, 6 dB less
    }

    [Fact]
    public void SoundBendsRoundAPillar()
    {
        var pillar = new BoxScene().Add(new Vector3(5f, 0f, 0f), new Vector3(0.6f, 20f, 0.6f), Hard);
        var wall = new BoxScene().Add(new Vector3(5f, 0f, 0f), new Vector3(0.6f, 60f, 60f), Hard);
        Vector3 source = new(10f, 0f, 0f);
        var round = Direct(Solve(pillar, Vector3.Zero, source, out _));
        var blocked = Direct(Solve(wall, Vector3.Zero, source, out _));
        Assert.True(round.Gain.Y > blocked.Gain.Y * 3f);
        Assert.True(round.Gain.Z < round.Gain.X); // the highs bend least
        Assert.True(round.Length > 10f);
    }

    [Fact]
    public void ASoundInTheNextRoomComesThroughTheDoorway()
    {
        // A rough-walled building split at x = 0, with a doorway at z 6..8. Listener and source are out of each other's sight.
        var scene = BoxScene.Room(new Vector3(20f, 4f, 20f), Rough);
        scene.Add(new Vector3(0f, 0f, -2f), new Vector3(0.4f, 4f, 16f), Rough);
        scene.Add(new Vector3(0f, 0f, 9f), new Vector3(0.4f, 4f, 2f), Rough);
        Vector3 listener = new(-5f, 0f, 0f);
        var heard = Solve(scene, listener, new Vector3(5f, 0f, 0f), out _);
        Assert.True(heard.Occluded);
        Assert.True(heard.Reverb.Y > Direct(heard).Gain.Y); // the bounces carry it, not the wall
    }

    [Fact]
    public void HardRoomsRingAndSoftRoomsDont()
    {
        Vector3 size = new(10f, 5f, 8f);
        Solve(BoxScene.Room(size, Rough), Vector3.Zero, new Vector3(2f, 0f, 0f), out var hard);
        Solve(BoxScene.Room(size, Soft), Vector3.Zero, new Vector3(2f, 0f, 0f), out var soft);
        Assert.Equal(0f, hard.Room.Openness);
        Assert.True(hard.Room.DecayTime.Y > soft.Room.DecayTime.Y * 5f);

        // Eyring's formula for the same room: 0.161 V / (-S ln(1 - a)).
        float volume = size.X * size.Y * size.Z, area = 2f * (size.X * size.Y + size.Y * size.Z + size.X * size.Z);
        float expected = 0.161f * volume / (-area * MathF.Log(1f - 0.05f));
        Assert.InRange(hard.Room.DecayTime.X, expected * 0.7f, expected * 1.3f);
    }

    [Fact]
    public void AMissingRoofCutsTheReverbShort()
    {
        var closed = BoxScene.Room(new Vector3(12f, 4f, 12f), Rough);
        var yard = new BoxScene().Add(new Vector3(0f, -2.2f, 0f), new Vector3(13f, 0.4f, 13f), Rough);
        foreach (float side in new[] { -6.2f, 6.2f })
        {
            yard.Add(new Vector3(side, 0f, 0f), new Vector3(0.4f, 4f, 13f), Rough);
            yard.Add(new Vector3(0f, 0f, side), new Vector3(13f, 4f, 0.4f), Rough);
        }
        var inside = Solve(closed, Vector3.Zero, new Vector3(3f, 0f, 0f), out var room);
        var outside = Solve(yard, Vector3.Zero, new Vector3(3f, 0f, 0f), out var open);
        Assert.True(open.Room.Openness > 0.2f);
        Assert.True(open.Room.DecayTime.Y < room.Room.DecayTime.Y * 0.5f);
        Assert.True(outside.Reverb.Y < inside.Reverb.Y);
    }
}
