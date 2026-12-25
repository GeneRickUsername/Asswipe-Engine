using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>
/// Players' voices (<c>- type: voiceChat</c>, id <see cref="DefaultId"/>). The defaults here are the fallback when the file is
/// missing. Levels are RMS in dB, 0 being the loudest a microphone can deliver.
/// </summary>
public sealed class VoiceChatPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")]
    public string ID { get; set; } = DefaultId;

    // ---- in the world
    /// <summary>Metres at which a voice is at full loudness, and past which it isn't heard (the server doesn't send it either).</summary>
    public float ReferenceDistance = 1.5f;
    public float MaxDistance = 40f;
    /// <summary>Extra metres the server sends to, since a listener's camera isn't exactly where their body is.</summary>
    public float RelayMargin = 10f;
    public float Volume = 1f;
    /// <summary>Against other sounds when every mixer voice is busy.</summary>
    public float Priority = 20f;
    /// <summary>Where a voice comes from when nothing has a Speaker for it: this bone, or without it this far (m) above the origin.</summary>
    public string MouthBone = "head";
    public float BonelessHeight = 0.8f;

    // ---- under water
    /// <summary>Above this (Hz) a voice under water is lost, which opens and closes this often a second, by up to this share.</summary>
    public float GurgleCutoff = 700f, GurgleRate = 14f, GurgleDepth = 0.8f;
    public GrainLayer GurgleBubbles = new() { Rate = 45f, MinFrequency = 180f, MaxFrequency = 800f, Slide = 1.7f, GrainLength = 0.035f };

    // ---- hearing when someone talks (open microphone)
    /// <summary>Never opens below this level.</summary>
    public float MinLevel = -55f;
    /// <summary>dB over the background noise at which it opens, and under which it closes again.</summary>
    public float OpenAbove = 12f;
    public float CloseAbove = 6f;
    /// <summary>dB per second the background estimate creeps up; it falls at once.</summary>
    public float NoiseRise = 3f;
    /// <summary>Seconds it stays open after the last loud moment.</summary>
    public float Hold = 0.4f;

    // ---- evening out microphones
    /// <summary>Level speech is brought to. Slowly, so a shout is still louder than a whisper.</summary>
    public float TargetLevel = -20f;
    public float MaxBoost = 20f;
    public float MaxCut = 15f;
    public float LevelTime = 4f;

    // ---- the wire
    public int Bitrate = 32000;
    /// <summary>Packet loss (%) the encoder prepares for by repeating a little of the last packet in the next.</summary>
    public int ExpectedLoss = 10;
    public int MaxPacketBytes = 400;
    /// <summary>Packets a second the server takes from one player, and how many may come at once. Talking makes 50 a second.</summary>
    public float MaxPacketsPerSecond = 65f;
    public float PacketBurst = 25f;

    // ---- playing it back
    /// <summary>Seconds a voice waits so late packets still make it.</summary>
    public float Delay = 0.06f;
    /// <summary>Seconds that may pile up before the oldest are skipped.</summary>
    public float MaxDelay = 0.2f;
    /// <summary>Lost packets in a row that are guessed at before it falls silent.</summary>
    public int MaxGuesses = 4;
    /// <summary>Seconds of silence after which it gives its mixer voice back.</summary>
    public float IdleTime = 1f;
}
