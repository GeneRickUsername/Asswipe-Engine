using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Synth;

/// <summary>Plays a <see cref="ModalLayer"/>: each mode is a two-tap resonator struck once.</summary>
public sealed class ModalGenerator : ISoundGenerator
{
    private struct Mode
    {
        public float Feedback, Loss, Y1, Y2;
        /// <summary>Samples left to its 60 dB point.</summary>
        public int Left;
    }

    private readonly Mode[] _modes;

    public ModalGenerator(ModalLayer layer, float gain, float pitch, Random random)
    {
        float Vary() => 1f + layer.Jitter * (random.NextSingle() * 2f - 1f);
        _modes = new Mode[layer.Modes.Count];
        for (int i = 0; i < _modes.Length; i++)
        {
            var mode = layer.Modes[i];
            float angle = MathF.Min(MathF.Tau * mode.Frequency * pitch * Vary() / AudioFormat.SampleRate, MathF.PI * 0.9f);
            int length = Math.Max(1, (int)(mode.Decay * AudioFormat.SampleRate));
            float keep = MathF.Pow(0.001f, 1f / length);
            // y[n] = g r^n sin(n w), which starts at zero, so the strike itself doesn't click.
            _modes[i] = new Mode
            {
                Feedback = 2f * keep * MathF.Cos(angle),
                Loss = keep * keep,
                Y1 = 0f,
                Y2 = -mode.Gain * gain * Vary() * MathF.Sin(angle) / keep,
                Left = length,
            };
        }
    }

    public bool Render(Span<float> output)
    {
        bool ringing = false;
        for (int m = 0; m < _modes.Length; m++)
        {
            ref var mode = ref _modes[m];
            int count = Math.Min(output.Length, mode.Left);
            float y1 = mode.Y1, y2 = mode.Y2;
            for (int i = 0; i < count; i++)
            {
                output[i] += y1;
                float y = mode.Feedback * y1 - mode.Loss * y2;
                y2 = y1;
                y1 = y;
            }
            mode.Y1 = y1;
            mode.Y2 = y2;
            mode.Left -= count;
            ringing |= mode.Left > 0;
        }
        return ringing;
    }
}
