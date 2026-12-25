using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Audio;

/// <summary>One looping sound that swells, fades, speeds up and moves while it goes on, and turns into another when it is asked to.</summary>
public sealed class GoingSound
{
    /// <summary>Quieter than this it is stopped.</summary>
    private const float Silent = 0.01f;
    /// <summary>Seconds one sound takes to give way to the next.</summary>
    private const float Fade = 0.3f;

    private ActiveSound? _playing;
    private bool _solid;

    /// <summary>What it is, and how loud (0..1), device or not.</summary>
    public ProtoId<SoundPrototype> Sound { get; private set; }
    public float Level { get; private set; }

    /// <param name="wanted">How loud it should become.</param>
    /// <param name="swells">Seconds that takes, roughly.</param>
    /// <param name="throughSolid">The listener is on what makes it.</param>
    public void Go(SoundSystem system, PrototypeManager protos, ProtoId<SoundPrototype> sound, in Vector3D<double> at, float wanted, float rate, float swells, float dt, bool throughSolid)
    {
        if (wanted > 0f && (Sound.Id != sound.Id || _solid != throughSolid))
        {
            End(system);
            (Sound, _solid) = (sound, throughSolid);
        }
        Level += (wanted - Level) * (1f - MathF.Exp(-dt / MathF.Max(swells, 1e-3f)));
        if (_playing != null && !system.IsPlaying(_playing)) _playing = null;
        if (Level < Silent)
        {
            if (wanted <= 0f) End(system);
            return;
        }
        if (_playing == null && Sound.IsValid && protos.TryIndex<SoundPrototype>(Sound.Id!) is { } made) _playing = system.PlayRevving(at, made, rate, Level, _solid);
        if (_playing == null) return;
        (_playing.Position, _playing.Level) = (at, Level);
        _playing.Rate!.Rate = rate;
    }

    public void End(SoundSystem system)
    {
        if (_playing != null) system.Stop(_playing, Fade);
        (_playing, Level) = (null, 0f);
    }
}
