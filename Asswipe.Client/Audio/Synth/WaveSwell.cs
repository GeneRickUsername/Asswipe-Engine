using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Synth;

/// <summary>How loud the water of one shore is while waves come in: up with each crest, and slowly down as it runs out.</summary>
public struct WaveSwell
{
    /// <summary>0..1.</summary>
    public float Level;
    private bool _ready;

    /// <param name="height">Of the water over the still sea, where half a usual wave is 1.</param>
    /// <returns>How high a crest is that breaks now, or 0.</returns>
    public float Step(WaterSoundsPrototype rules, float height, float dt)
    {
        float to = float.Lerp(rules.SurfQuiet, 1f, Math.Clamp(height, 0f, 1f));
        Level += (to - Level) * (1f - MathF.Exp(-dt / MathF.Max(to > Level ? rules.SurfRise : rules.SurfFall, 1e-3f)));
        if (height < 0f) _ready = true;
        if (!_ready || height < rules.BreaksAt) return 0f;
        _ready = false;
        return height;
    }
}
