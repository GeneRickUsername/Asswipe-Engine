using System.Numerics;
using Asswipe.Client.Audio;
using Asswipe.Client.Audio.Acoustics;
using Asswipe.Client.Audio.Mixing;
using Asswipe.Client.Audio.Synth;
using Asswipe.Shared.Prototypes.Audio;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The mixer without a sound card: what goes in, and what comes out of each ear and when.</summary>
public sealed class AudioMixerTests
{
    /// <summary>Plays fixed samples once.</summary>
    private sealed class Samples(params float[] samples) : ISoundGenerator
    {
        private int _at;
        public bool Render(Span<float> output)
        {
            for (int i = 0; i < output.Length && _at < samples.Length; i++) output[i] += samples[_at++];
            return _at < samples.Length;
        }
    }

    private sealed class Endless : ISoundGenerator
    {
        public bool Render(Span<float> output) { for (int i = 0; i < output.Length; i++) output[i] += 0.1f; return true; }
    }

    /// <summary>Holds the thread that renders it until let go.</summary>
    private sealed class Stuck : ISoundGenerator
    {
        public readonly ManualResetEventSlim Rendering = new(), LetGo = new();
        public bool Render(Span<float> output)
        {
            Rendering.Set();
            LetGo.Wait(TimeSpan.FromSeconds(10));
            return false;
        }
    }

    private static EarTap Tap(int key, float delay, float left, float right) =>
        new() { Key = key, LeftDelay = delay, RightDelay = delay, Left = new Vector3(left), Right = new Vector3(right) };

    private static EarMix Mix(params EarTap[] taps)
    {
        var mix = new EarMix();
        mix.Taps.AddRange(taps);
        return mix;
    }

    private static (float[] Left, float[] Right) Render(AudioMixer mixer, int frames)
    {
        var stereo = new float[frames * 2];
        mixer.Render(stereo);
        return (stereo.Where((_, i) => i % 2 == 0).ToArray(), stereo.Where((_, i) => i % 2 == 1).ToArray());
    }

    [Fact]
    public void EachPathArrivesAtItsOwnTimeAndSide()
    {
        var mixer = new AudioMixer(4);
        mixer.Play(new Samples(0.5f), Mix(Tap(0, 1000f, 1f, 0f), Tap(5, 3000f, 0f, 0.5f)), 1f, 1f);
        var (left, right) = Render(mixer, 5000);
        Assert.Equal(0.5f, left[1000], 3);
        Assert.Equal(0.25f, right[3000], 3);
        Assert.All(left.Where((_, i) => i != 1000), v => Assert.True(MathF.Abs(v) < 1e-3f));
        Assert.All(right.Where((_, i) => i != 3000), v => Assert.True(MathF.Abs(v) < 1e-3f));
    }

    [Fact]
    public void AVoiceLastsUntilItsLastEchoIsHome()
    {
        var mixer = new AudioMixer(4);
        var voice = mixer.Play(new Samples(0.5f), Mix(Tap(0, 10f, 1f, 1f), Tap(5, 20000f, 1f, 1f)), 1f, 1f);
        Render(mixer, 19000);
        Assert.True(mixer.IsPlaying(voice));
        Render(mixer, 4000);
        Assert.False(mixer.IsPlaying(voice));
        Assert.Equal(0, mixer.ActiveVoices);
    }

    [Fact]
    public void AnOldHandleCannotTouchTheNextSound()
    {
        var mixer = new AudioMixer(1);
        var first = mixer.Play(new Samples(0.5f), Mix(Tap(0, 10f, 1f, 1f)), 1f, 1f);
        Render(mixer, 2000);
        var second = mixer.Play(new Endless(), Mix(Tap(0, 10f, 1f, 1f)), 1f, 1f);
        mixer.Stop(first);
        Render(mixer, 48000);
        Assert.False(mixer.IsPlaying(first));
        Assert.True(mixer.IsPlaying(second));
        mixer.Stop(second);
        Render(mixer, 48000);
        Assert.False(mixer.IsPlaying(second));
    }

    [Fact]
    public async Task TheGameDoesNotWaitForTheRestOfTheMix()
    {
        var mixer = new AudioMixer(4);
        var other = mixer.Play(new Endless(), Mix(Tap(0, 10f, 1f, 1f)), 1f, 1f);
        var stuck = new Stuck();
        mixer.Play(stuck, Mix(Tap(0, 10f, 1f, 1f)), 1f, 1f);
        var audio = Task.Run(() => Render(mixer, 256));
        Assert.True(stuck.Rendering.Wait(TimeSpan.FromSeconds(5)));

        var game = Task.Run(() =>
        {
            mixer.SetReverb(Vector3.One);
            Assert.True(mixer.Aim(other, Mix(Tap(0, 20f, 1f, 1f))));
            Assert.True(mixer.Play(new Endless(), Mix(Tap(0, 10f, 1f, 1f)), 1f, 1f).IsValid);
        });
        bool finished = await Task.WhenAny(game, Task.Delay(TimeSpan.FromSeconds(2))) == game;
        stuck.LetGo.Set();
        await Task.WhenAll(audio, game);
        Assert.True(finished);
    }

    [Fact]
    public void WhenFullTheQuietestSoundGivesWay()
    {
        var mixer = new AudioMixer(2);
        var loud = mixer.Play(new Endless(), Mix(Tap(0, 10f, 0.8f, 0.8f)), 0.8f, 1f);
        var quiet = mixer.Play(new Endless(), Mix(Tap(0, 10f, 0.1f, 0.1f)), 0.1f, 1f);
        Assert.False(mixer.Play(new Endless(), Mix(Tap(0, 10f, 0.05f, 0.05f)), 0.05f, 1f).IsValid);
        Assert.True(mixer.Play(new Endless(), Mix(Tap(0, 10f, 0.5f, 0.5f)), 0.5f, 1f).IsValid);
        Assert.True(mixer.IsPlaying(loud));
        Assert.False(mixer.IsPlaying(quiet));
    }

    [Fact]
    public void TheMixNeverClips()
    {
        var mixer = new AudioMixer(4) { MasterVolume = 2f };
        for (int i = 0; i < 4; i++)
            mixer.Play(new Samples(Enumerable.Range(0, 9600).Select(n => MathF.Sin(n * 0.05f)).ToArray()), Mix(Tap(0, 1f, 1f, 1f)), 1f, 1f);
        var (left, _) = Render(mixer, 9600);
        Assert.InRange(left.Max(MathF.Abs), 0.8f, 0.951f);
    }

    [Theory]
    [InlineData(0.5f)]
    [InlineData(2f)]
    public void TheReverbDiesInTheTimeTheRoomSaysAndKeepsItsEnergy(float seconds)
    {
        var reverb = new LateReverb();
        reverb.SetDecay(new Vector3(seconds));
        int block = 256, rate = AudioFormat.SampleRate;
        float[] Pass(float impulse)
        {
            var input = new float[block];
            var left = new float[block];
            var right = new float[block];
            input[0] = impulse;
            reverb.Render(input, left, right);
            return left.Concat(right).ToArray();
        }
        for (int i = 0; i < rate * 3 / block; i++) Pass(0f); // let the decay time settle

        var energy = new List<float>();
        float gain = reverb.InputGain.Y;
        for (int i = 0; i < seconds * 1.5f * rate / block; i++) energy.Add(Pass(i == 0 ? gain : 0f).Sum(v => v * v));
        Assert.InRange(energy.Sum(), 0.5f, 1.5f);

        // Slope between two stretches a quarter of the decay apart: 15 dB.
        int quarter = (int)(seconds * 0.25f * rate / block), window = Math.Max(4, quarter / 3);
        float early = energy.Skip(quarter).Take(window).Sum(), late = energy.Skip(quarter * 2).Take(window).Sum();
        Assert.InRange(10f * MathF.Log10(early / late), 11f, 19f);
    }

    [Fact]
    public void ASoundOnTheRightReachesTheRightEarFirstAndBrighter()
    {
        var settings = new AcousticsPrototype();
        var source = new SourceAcoustics();
        source.Paths.Add(new AcousticPath { Direction = Vector3.UnitX, Length = 5f, Gain = Vector3.One });
        var mix = new EarMix();
        EarPlacement.Place(source, default, -Vector3.UnitZ, Vector3.UnitX, 1f, settings, mix);
        var tap = Assert.Single(mix.Taps);
        Assert.True(tap.RightDelay < tap.LeftDelay);
        Assert.True(tap.Right.Y > tap.Left.Y);
        Assert.True(tap.Left.Z / tap.Left.X < tap.Right.Z / tap.Right.X);
        Assert.Equal(5f / settings.SpeedOfSound * AudioFormat.SampleRate, tap.RightDelay, 1);
    }

    [Theory]
    [InlineData(1, 16)]
    [InlineData(1, 24)]
    [InlineData(3, 32)]
    public void WavFilesAreReadAndMixedToMono(int format, int bits)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        float[] left = { 0f, 0.5f, -0.5f }, right = { 0f, 0.25f, -0.25f };
        int bytes = bits / 8, size = left.Length * 2 * bytes;
        w.Write("RIFF"u8); w.Write(36 + 10 + size); w.Write("WAVE"u8);
        w.Write("LIST"u8); w.Write(1); w.Write((byte)0); w.Write((byte)0); // an odd-sized chunk to skip, with its padding
        w.Write("fmt "u8); w.Write(16); w.Write((short)format); w.Write((short)2); w.Write(22050); w.Write(22050 * 2 * bytes); w.Write((short)(2 * bytes)); w.Write((short)bits);
        w.Write("data"u8); w.Write(size);
        for (int i = 0; i < left.Length; i++)
            foreach (float v in new[] { left[i], right[i] })
            {
                if (format == 3) w.Write(v);
                else if (bits == 16) w.Write((short)(v * 32768f));
                else { int n = (int)(v * 8388608f); w.Write((byte)n); w.Write((byte)(n >> 8)); w.Write((byte)(n >> 16)); }
            }
        w.Flush();
        var clip = WavReader.Read(stream.ToArray());
        Assert.Equal(22050, clip.SampleRate);
        Assert.Equal(3, clip.Samples.Length);
        Assert.Equal(0.375f, clip.Samples[1], 3);
        Assert.Equal(-0.375f, clip.Samples[2], 3);
    }

    [Fact]
    public void ARecordingPlaysAtItsOwnSpeed()
    {
        var clip = new AudioClip(Enumerable.Repeat(1f, 24000).ToArray(), 24000);
        var second = new float[AudioFormat.SampleRate];
        Assert.False(new ClipGenerator(clip, 1f, 1f, loop: false).Render(second));
        Assert.All(second, v => Assert.Equal(1f, v));
        var half = new float[AudioFormat.SampleRate];
        new ClipGenerator(clip, 1f, 2f, loop: false).Render(half);
        Assert.Equal(24000, half.Count(v => v > 0.5f));
    }
}
