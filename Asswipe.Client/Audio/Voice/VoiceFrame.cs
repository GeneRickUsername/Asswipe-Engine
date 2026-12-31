namespace Asswipe.Client.Audio.Voice;

/// <summary>20 ms of someone talking, compressed.</summary>
/// <param name="Data">Opus, mono.</param>
/// <param name="Last">The speaker pauses after it.</param>
public readonly record struct VoiceFrame(byte[] Data, bool Last)
{
    /// <summary>Samples in one, at <see cref="AudioFormat.SampleRate"/> (48 kHz, which Opus runs at too).</summary>
    public const int Samples = AudioFormat.SampleRate / 50;
}
