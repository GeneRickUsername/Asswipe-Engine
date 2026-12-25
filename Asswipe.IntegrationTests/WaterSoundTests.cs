using System.Numerics;
using Asswipe.Client.Audio;
using Asswipe.Client.Audio.Acoustics;
using Asswipe.Client.Audio.Mixing;
using Asswipe.Client.Audio.Synth;
using Asswipe.Client.Audio.Voice;
using Asswipe.Client.Systems.Audio;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Systems.Body;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What water does to sounds, without a sea.</summary>
public sealed class WaterSoundTests
{
    private static readonly AcousticsPrototype Settings = new();

    private static EarTap Hear(float ear, float source, float metres = 20f)
    {
        var sound = new SourceAcoustics();
        sound.Paths.Add(new AcousticPath { Direction = Vector3.UnitX, Length = metres, Gain = AcousticSolver.AirGain(Settings, metres) / metres });
        var mix = new EarMix();
        EarPlacement.Place(sound, default, -Vector3.UnitZ, Vector3.UnitX, 1f, Settings, mix, SoundMedium.Between(Settings, ear, source));
        return Assert.Single(mix.Taps);
    }

    [Fact]
    public void TheSurfaceMufflesBothWays()
    {
        var air = Hear(0f, 0f);
        foreach (var across in new[] { Hear(1f, 0f), Hear(0f, 1f) })
        {
            Assert.True(across.Right.Length() < air.Right.Length() * 0.3f);
            Assert.True(across.Right.Z / across.Right.X < air.Right.Z / air.Right.X * 0.1f);
        }
        // Halfway in it is in between, so nothing jumps.
        Assert.InRange(Hear(0.5f, 0f).Right.Y, Hear(1f, 0f).Right.Y, air.Right.Y);
    }

    [Fact]
    public void WaterCarriesFartherFasterAndFromNoSide()
    {
        var (air, water) = (Hear(0f, 0f), Hear(1f, 1f));
        Assert.True(water.Right.X > air.Right.X * 1.3f);
        Assert.True(water.RightDelay < air.RightDelay / 4f);
        Assert.True(water.Left.Y / water.Right.Y > 0.6f && air.Left.Y / air.Right.Y < 0.2f);
        Assert.True(Hear(1f, 1f, 1f).Right.X <= 1f); // no louder than where it is made
    }

    [Fact]
    public void AVoiceUnderWaterIsDullAndUneven()
    {
        static float Loud(float hertz, bool wet)
        {
            var gurgle = new Gurgle(new VoiceChatPrototype());
            float sum = 0f;
            for (int i = 0; i < AudioFormat.SampleRate; i++)
            {
                float y = gurgle.Next(0.2f * MathF.Sin(MathF.Tau * hertz * i / AudioFormat.SampleRate), wet);
                Assert.InRange(y, -1f, 1f);
                sum += y * y;
            }
            return MathF.Sqrt(sum / AudioFormat.SampleRate);
        }
        Assert.Equal(0.2f / MathF.Sqrt(2f), Loud(3000f, false), 0.001f);
        Assert.True(Loud(150f, true) > 0.04f);
        Assert.True(Loud(3000f, true) < Loud(3000f, false) * 0.5f);
        // Nobody talks, nothing bubbles.
        Assert.Equal(0f, Loud(0f, true));
    }

    [Fact]
    public void TalkingUsesUpTheBreath()
    {
        var breath = new BreathingComponent();
        float talked = 0f;
        for (; Breath.Speak(ref breath, 0.02f); talked += 0.02f) { }
        Assert.InRange(talked, 35f, 37f); // three minutes at five times the use
    }

    [Fact]
    public void SurfComesInWithEachWaveAndRunsOutSlowly()
    {
        var rules = new WaterSoundsPrototype();
        var swell = new WaveSwell();
        int broke = 0;
        float most = 0f, least = 1f, highest = 0f;
        for (float t = 0f; t < 40f; t += 0.02f)
        {
            float height = MathF.Sin(MathF.Tau * t / 8f);
            if (swell.Step(rules, height, 0.02f) > 0f) broke++;
            if (t < 16f) continue;
            if (swell.Level > most) (most, highest) = (swell.Level, height);
            least = MathF.Min(least, swell.Level);
        }
        Assert.InRange(broke, 4, 5);
        Assert.True(most > 0.8f && least < 0.5f && highest > 0f, $"{least} to {most}");
    }

    [Theory]
    [InlineData(0.3f, 0.45f, 0.4f, true)]
    [InlineData(0.45f, 0.5f, 0.4f, false)]
    [InlineData(0.95f, 0.05f, 0f, true)]
    [InlineData(0.95f, 0.05f, 0.5f, false)]
    [InlineData(0.4f, 0.4f, 0.4f, false)]
    public void AStrokeIsHeardOncePerTurn(float was, float now, float point, bool passed) => Assert.Equal(passed, WaterSoundSystem.Passed(was, now, point));
}
