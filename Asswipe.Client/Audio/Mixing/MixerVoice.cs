using System.Numerics;
using Asswipe.Client.Audio.Synth;

namespace Asswipe.Client.Audio.Mixing;

/// <summary>
/// One playing sound. Its dry signal goes into a ring once; every path it takes to the listener reads the ring at that
/// path's own delay. It lives on after the source falls silent, until the last echo has come back.
///
/// Whoever calls into a voice holds <see cref="Sync"/>; only <see cref="Active"/> and <see cref="Generation"/> may be read
/// without it.
/// </summary>
internal sealed class MixerVoice
{
    /// <summary>1.37 s: a path of about 460 m.</summary>
    private const int RingSize = 1 << 16;
    /// <summary>A delay that jumps further than this (samples) fades to the new place instead of gliding there with a pitch squeal.</summary>
    private const float MaxGlide = AudioFormat.SampleRate * 0.03f;
    /// <summary>Paths on their way out keep a slot until silent, so there are more slots than paths.</summary>
    private const int Slots = 24;

    private struct PathSlot
    {
        public int Key;
        /// <summary>Playing, or fading out.</summary>
        public bool Active;
        /// <summary>Fading out: its path is gone, so its key can't be matched again.</summary>
        public bool Leaving;
        public bool Seen;
        public DelayChannel Left, Right;

        public readonly float Loudness => MathF.Max(Left.Loudness, Right.Loudness);
    }

    /// <summary>The dry signal in bands.</summary>
    private readonly Vector3[] _ring = new Vector3[RingSize];
    private BandSplit _bands;
    private readonly PathSlot[] _slots = new PathSlot[Slots];
    private DelayChannel _reverb;
    private ISoundGenerator? _source;
    private int _write, _tail;
    private float _fade, _fadeStep;

    private volatile bool _active;
    private volatile int _generation;

    /// <summary>One per voice, so the game thread never waits for the whole mix to be rendered.</summary>
    public object Sync { get; } = new();
    public bool Active => _active;
    /// <summary>Goes up each time the voice is reused, so an old handle can't touch the new sound.</summary>
    public int Generation => _generation;
    public float Priority { get; private set; }

    /// <summary>What it would cost to lose it.</summary>
    public float Importance
    {
        get
        {
            float loudest = _reverb.Loudness;
            foreach (ref readonly var slot in _slots.AsSpan())
                if (slot.Active) loudest = MathF.Max(loudest, slot.Loudness);
            return loudest * Priority;
        }
    }

    /// <param name="reverbScale">The reverb's input gain per band.</param>
    public void Start(ISoundGenerator source, EarMix mix, float priority, Vector3 reverbScale)
    {
        Array.Clear(_ring);
        Array.Clear(_slots);
        _reverb = default;
        _bands.Clear();
        _source = source;
        _write = 0;
        _tail = 0;
        _fade = 1f;
        _fadeStep = 0f;
        Priority = priority;
        _generation++;
        _active = true;
        Aim(mix, fadeIn: false);
        _reverb.TargetGain = mix.Reverb * reverbScale;
        _reverb.Snap(fadeIn: false);
        _reverb.TargetGain = mix.Reverb;
    }

    public void Kill()
    {
        _active = false;
        _source = null;
        _generation++;
    }

    /// <summary>Fades the source out; its echoes still ring out.</summary>
    public void Stop(float seconds) => _fadeStep = 1f / MathF.Max(1f, seconds * AudioFormat.SampleRate);

    /// <summary>Points the paths at new delays and gains. New ones fade in, missing ones fade out.</summary>
    public void Aim(EarMix mix, bool fadeIn = true)
    {
        for (int i = 0; i < Slots; i++) _slots[i].Seen = false;
        foreach (var tap in mix.Taps)
        {
            int at = Find(tap.Key);
            if (at >= 0 && MathF.Abs(_slots[at].Left.TargetDelay - tap.LeftDelay) > MaxGlide) at = -1;
            bool fresh = at < 0;
            if (fresh) at = FreeSlot();
            if (at < 0) continue;
            ref var slot = ref _slots[at];
            if (fresh) slot = new PathSlot { Key = tap.Key, Active = true };
            slot.Seen = true;
            slot.Left.TargetDelay = tap.LeftDelay;
            slot.Left.TargetGain = tap.Left;
            slot.Right.TargetDelay = tap.RightDelay;
            slot.Right.TargetGain = tap.Right;
            if (!fresh) continue;
            slot.Left.Snap(fadeIn);
            slot.Right.Snap(fadeIn);
        }
        for (int i = 0; i < Slots; i++)
        {
            ref var slot = ref _slots[i];
            if (!slot.Active || slot.Seen) continue;
            slot.Leaving = true;
            slot.Left.TargetGain = slot.Right.TargetGain = Vector3.Zero;
        }
        _reverb.TargetGain = mix.Reverb;
        _reverb.TargetDelay = mix.ReverbDelay;
    }

    private int Find(int key)
    {
        for (int i = 0; i < Slots; i++)
            if (_slots[i].Active && !_slots[i].Leaving && !_slots[i].Seen && _slots[i].Key == key) return i;
        return -1;
    }

    /// <summary>An empty slot, or failing that the quietest one that is leaving anyway.</summary>
    private int FreeSlot()
    {
        int best = -1;
        for (int i = 0; i < Slots; i++)
        {
            if (!_slots[i].Active) return i;
            if (_slots[i].Leaving && (best < 0 || _slots[i].Loudness < _slots[best].Loudness)) best = i;
        }
        return best;
    }

    /// <param name="dry">Scratch, as long as the outputs.</param>
    /// <param name="reverbScale">The reverb's input gain per band.</param>
    public void Render(Span<float> dry, Span<float> left, Span<float> right, Span<float> reverb, Vector3 reverbScale, float follow)
    {
        dry.Clear();
        if (_source != null && !_source.Render(dry)) _source = null;
        if (_fadeStep > 0f)
        {
            for (int i = 0; i < dry.Length; i++)
            {
                dry[i] *= _fade;
                _fade = MathF.Max(0f, _fade - _fadeStep);
            }
            if (_fade <= 0f) _source = null;
        }

        int start = _write, mask = RingSize - 1;
        for (int i = 0; i < dry.Length; i++) _ring[(start + i) & mask] = _bands.Split(dry[i]);
        _bands.Settle();
        _write = (start + dry.Length) & mask;

        float longest = _reverb.TargetDelay;
        for (int i = 0; i < Slots; i++)
        {
            ref var slot = ref _slots[i];
            if (!slot.Active) continue;
            if (slot.Leaving && slot.Left.Quiet && slot.Right.Quiet) { slot.Active = false; continue; }
            if (!slot.Left.Quiet) slot.Left.Render(_ring, start, left, follow);
            if (!slot.Right.Quiet) slot.Right.Render(_ring, start, right, follow);
            longest = MathF.Max(longest, MathF.Max(slot.Left.TargetDelay, slot.Right.TargetDelay));
        }
        Vector3 gain = _reverb.TargetGain;
        _reverb.TargetGain = gain * reverbScale;
        if (!_reverb.Quiet) _reverb.Render(_ring, start, reverb, follow);
        _reverb.TargetGain = gain;

        // The source has ended: wait for the slowest path to deliver its last sample.
        if (_source != null) { _tail = 0; return; }
        _tail += dry.Length;
        if (_tail > Math.Min(longest, RingSize) + 2 * dry.Length) Kill();
    }
}
