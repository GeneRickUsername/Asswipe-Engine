namespace Asswipe.Client.Audio.Mixing;

/// <summary>A playing sound in the <see cref="AudioMixer"/>. Safe to keep after it ends. <c>default</c> is no sound.</summary>
public readonly record struct VoiceHandle(int Index, int Generation)
{
    public bool IsValid => Generation != 0;
}
