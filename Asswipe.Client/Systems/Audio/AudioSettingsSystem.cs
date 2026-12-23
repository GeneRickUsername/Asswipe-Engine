using Asswipe.Client.Audio;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Audio;

/// <summary>Holds the <see cref="AudioSettings"/>. The sound and voice systems read them every frame, so a change is heard at once.</summary>
public sealed class AudioSettingsSystem : EntitySystem
{
    private AudioSettings? _current;

    public AudioSettings Current => _current ??= AudioSettings.Load(LogWarning);

    /// <param name="save">False while a slider is still moving.</param>
    public void Change(Action<AudioSettings> change, bool save = true)
    {
        change(Current);
        Current.Clamp();
        if (save) Current.Save(LogWarning);
    }
}
