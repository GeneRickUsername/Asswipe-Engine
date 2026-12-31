using Silk.NET.Maths;
using System.Numerics;
using Arch.Core;
using Asswipe.Client.Audio;
using Asswipe.Client.Audio.Voice;
using Asswipe.Client.Systems.Audio;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Audio;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Audio;
using LiteNetLib.Utils;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Voice chat without a microphone, a sound device or a network: who hears whom, what is sent, and what comes out.</summary>
public sealed class VoiceChatTests
{
    private static readonly VoiceChatPrototype Tuning = new();

    private static float[] Tone(int frame, float gain)
    {
        var samples = new float[VoiceFrame.Samples];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = gain * MathF.Sin(MathF.Tau * 220f * (frame * VoiceFrame.Samples + i) / AudioFormat.SampleRate);
        return samples;
    }

    /// <summary>Half a second of quiet, a second of a loud tone, then a second of quiet.</summary>
    private static List<VoiceFrame> Speak(bool? key = null)
    {
        var sent = new List<VoiceFrame>();
        var encoder = new VoiceEncoder(Tuning);
        for (int f = 0; f < 125; f++) encoder.Process(Tone(f, f is >= 25 and < 75 ? 0.2f : 0.0005f), key, sent.Add);
        return sent;
    }

    private static float Play(VoiceStream stream, int frames, out bool going)
    {
        float peak = 0f;
        going = true;
        for (int block = 0; block < frames * VoiceFrame.Samples / 240 && going; block++)
        {
            var output = new float[240];
            going = stream.Render(output);
            foreach (float v in output) peak = MathF.Max(peak, MathF.Abs(v));
        }
        return peak;
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)] // the living don't hear ghosts
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void OnlyGhostsHearGhosts(bool listener, bool speaker, bool hears) => Assert.Equal(hears, GhostRules.CanPerceive(listener, speaker));

    [Fact]
    public void AGhostIsAPlayerWithoutALivingBody()
    {
        var world = World.Create();
        var body = world.Create();
        Assert.False(GhostRules.IsGhost(body));
        world.Add(body, new DeadComponent("test"));
        Assert.True(GhostRules.IsGhost(body));
        Assert.True(GhostRules.IsGhost(Entity.Null));
        World.Destroy(world);
    }

    [Fact]
    public void AVoiceComesFromTheSpeakerSetToItsBody()
    {
        var world = World.Create();
        var body = world.Create(new TransformComponent());
        var other = world.Create(new TransformComponent());
        var camera = world.Create(new TransformComponent(), new SpeakerComponent { Voice = body });
        Assert.Equal(camera, VoicePlaybackSystem.OutletOf(world, body));
        Assert.Equal(Entity.Null, VoicePlaybackSystem.OutletOf(world, other));
        World.Destroy(world);
    }

    [Fact]
    public void AnOpenMicrophoneSendsOnlySpeech()
    {
        var sent = Speak();
        int hold = (int)(Tuning.Hold * 50);
        Assert.InRange(sent.Count, 50, 50 + hold + 3);
        Assert.True(sent[^1].Last);
        Assert.DoesNotContain(sent.SkipLast(1), f => f.Last);
        Assert.All(sent, f => Assert.InRange(f.Data.Length, 1, Tuning.MaxPacketBytes));
        Assert.Empty(Speak(key: false));
    }

    [Fact]
    public void SpeechSurvivesLostAndSwappedPackets()
    {
        var sent = Speak();
        var stream = new VoiceStream(Tuning);
        stream.Resume();
        float peak = 0f;
        // Every pair arrives the wrong way round, and one packet in ten not at all.
        for (int i = 0; i + 1 < sent.Count; i += 2)
        {
            if ((i + 1) % 10 != 1) stream.Push((ushort)(65530 + i + 1), sent[i + 1]); // wraps on the way
            stream.Push((ushort)(65530 + i), sent[i]);
            peak = MathF.Max(peak, Play(stream, 2, out bool going));
            Assert.True(going);
        }
        Assert.InRange(peak, 0.05f, 1.2f);
    }

    [Fact]
    public void AVoiceGivesUpItsPlaceWhenSilentAndCanComeBack()
    {
        var sent = Speak();
        var stream = new VoiceStream(Tuning);
        stream.Resume();
        for (ushort i = 0; i < 5; i++) stream.Push(i, sent[i + 5]);
        Assert.True(Play(stream, 10, out _) > 0.01f);
        Play(stream, 100, out bool going);
        Assert.False(going);
        Assert.True(stream.Finished);

        // The next sentence carries on from the number after the last one sent.
        for (ushort i = 5; i < 10; i++) stream.Push(i, sent[i + 5]);
        Assert.True(stream.HasFrames);
        stream.Resume();
        Assert.True(Play(stream, 10, out _) > 0.01f);
    }

    [Fact]
    public void GarbageIsSilence()
    {
        var stream = new VoiceStream(Tuning);
        stream.Resume();
        for (ushort i = 0; i < 5; i++) stream.Push(i, new VoiceFrame([0xFF, 0xFF, 0xFF], false));
        Assert.True(float.IsFinite(Play(stream, 10, out bool going)));
        Assert.True(going);
    }

    [Fact]
    public void MessagesSurviveTheWire()
    {
        var said = new VoiceMessage { Sequence = 65535, Last = true, Ghost = true, Position = new Vector3D<double>(6371000.002, -2, 3), Data = [1, 2, 3] };
        var writer = new NetDataWriter();
        said.Serialize(writer);
        var read = new VoiceMessage();
        read.Deserialize(new NetDataReader(writer.CopyData()));
        Assert.Equal((said.Sequence, said.Last, said.Ghost, said.Position), (read.Sequence, read.Last, read.Ghost, read.Position));
        Assert.Equal(said.Data, read.Data);

        var heard = new HeardVoiceMessage { Speaker = 4, BodyNetId = 77, Position = new Vector3D<double>(5, 6, 7), Sequence = 9, Data = [4, 5] };
        writer.Reset();
        heard.Serialize(writer);
        var got = new HeardVoiceMessage();
        got.Deserialize(new NetDataReader(writer.CopyData()));
        Assert.Equal((heard.Speaker, heard.BodyNetId, heard.Position, heard.Sequence, heard.Last), (got.Speaker, got.BodyNetId, got.Position, got.Sequence, got.Last));
        Assert.Equal(heard.Data, got.Data);
    }
}
