using Asswipe.Client.Systems.Audio;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Synth;

/// <summary>Hears one wheel go up and down on its spring.</summary>
public struct SpringStroke
{
    /// <summary>A wheel that turned back by less than this (m) goes on the way it went.</summary>
    private const float Back = 0.01f;

    private float _drop, _speed, _peak, _from, _to;
    private bool _known, _told;

    /// <summary>What is to be heard of it now: how loud, 0 for nothing.</summary>
    public readonly record struct Noise(float Thud, float Stop, float Creak);

    /// <param name="drop">How far (m) the wheel hangs down.</param>
    /// <param name="stop">How far when it is all the way up.</param>
    public Noise Step(CarSoundsPrototype rules, float drop, float stop, float dt)
    {
        if (!_known || dt <= 0f)
        {
            if (!_known) (_known, _drop, _from, _to) = (true, drop, drop, drop);
            return default;
        }
        _speed += ((_drop - drop) / dt - _speed) * (1f - MathF.Exp(-dt / MathF.Max(rules.Evens, 1e-3f)));
        _drop = drop;

        var (thud, hits) = (0f, 0f);
        _peak = MathF.Max(_peak, _speed);
        if (_speed < rules.ThudFrom * 0.5f) (_peak, _told) = (MathF.Max(_speed, 0f), false);
        // Heard once it is past its fastest, when it is known how hard it was.
        else if (!_told && _peak >= rules.ThudFrom && _speed < _peak * 0.95f)
        {
            _told = true;
            float loud = SoundCueSystem.VolumeOf(_peak - rules.ThudFrom, rules.ThudFull - rules.ThudFrom, rules.Least);
            if (drop <= stop + rules.StopNear) hits = loud; else thud = loud;
        }

        float creak = 0f;
        bool down = _to > _from;
        if (_to == _from || (down ? drop > _to : drop < _to)) _to = drop;
        else if (MathF.Abs(drop - _to) > Back)
        {
            float went = MathF.Abs(_to - _from);
            if (went >= rules.CreakFrom) creak = SoundCueSystem.VolumeOf(went - rules.CreakFrom, rules.CreakFull - rules.CreakFrom, rules.Least);
            (_from, _to) = (_to, drop);
        }
        return new Noise(thud, hits, creak);
    }
}
