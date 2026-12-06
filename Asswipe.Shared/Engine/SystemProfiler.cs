using System.Diagnostics;

namespace Asswipe.Shared.Engine;

/// <summary>
/// Per-system timing for every <see cref="IEntitySystem.Update"/> tick, measured with <see cref="Stopwatch"/>
/// timestamps on the simulation/render thread by <see cref="SystemRegistry"/>.
///
/// Keeps a rolling window of <see cref="WindowSize"/> frames per system and for the whole frame, from which
/// last/average/min/max and share-of-frame are computed on demand (so profiling costs two timestamps per
/// system per frame while nobody is looking).
/// </summary>
public sealed class SystemProfiler
{
    public const int WindowSize = 240;

    public sealed class SystemStats
    {
        public required string Name { get; init; }
        public required ExecutionPhase Phase { get; init; }

        internal readonly double[] Samples = new double[WindowSize];
        internal double CurrentFrameMs;
        internal bool TickedThisFrame;

        public double LastMs { get; internal set; }
        public double AverageMs { get; internal set; }
        public double MinMs { get; internal set; }
        public double MaxMs { get; internal set; }

        /// <summary>Share of the last frame's total time, 0..100.</summary>
        public double PercentOfFrame { get; internal set; }
        public long TotalTicks { get; internal set; }

        /// <summary>Copies the rolling history (oldest first) into <paramref name="destination"/>; returns the count.</summary>
        public int CopyHistory(Span<float> destination, int head, int count)
        {
            int n = Math.Min(count, destination.Length);
            for (int i = 0; i < n; i++)
            {
                int index = (head - n + i + WindowSize) % WindowSize;
                destination[i] = (float)Samples[index];
            }
            return n;
        }
    }

    private readonly Dictionary<IEntitySystem, SystemStats> _stats = new(ReferenceEqualityComparer.Instance);
    private readonly double[] _frameSamples = new double[WindowSize];
    private readonly double _tickToMs = 1000.0 / Stopwatch.Frequency;

    private int _head;
    private int _count;

    public bool Enabled { get; set; } = true;

    public IReadOnlyCollection<SystemStats> Systems => _stats.Values;
    public double LastFrameMs { get; private set; }
    public int SampleCount => _count;
    public int Head => _head;

    public static long Timestamp() => Stopwatch.GetTimestamp();

    internal void Record(IEntitySystem system, ExecutionPhase phase, long startTimestamp)
    {
        if (!Enabled) return;

        double ms = (Stopwatch.GetTimestamp() - startTimestamp) * _tickToMs;

        if (!_stats.TryGetValue(system, out var stats))
        {
            stats = new SystemStats { Name = system.GetType().Name, Phase = phase };
            _stats[system] = stats;
        }

        stats.CurrentFrameMs += ms;
        stats.TickedThisFrame = true;
        stats.TotalTicks++;
    }

    /// <summary>Closes the frame: pushes each system's accumulated time and the whole frame time into the window.</summary>
    public void EndFrame(double frameMs)
    {
        if (!Enabled) return;

        LastFrameMs = frameMs;
        _frameSamples[_head] = frameMs;

        foreach (var stats in _stats.Values)
        {
            stats.Samples[_head] = stats.CurrentFrameMs;
            stats.LastMs = stats.CurrentFrameMs;
            stats.PercentOfFrame = frameMs > 0 ? stats.CurrentFrameMs / frameMs * 100.0 : 0;
            stats.CurrentFrameMs = 0;
            stats.TickedThisFrame = false;
        }

        _head = (_head + 1) % WindowSize;
        _count = Math.Min(_count + 1, WindowSize);
    }

    /// <summary>Recomputes average/min/max over the rolling window for every system.</summary>
    public void ComputeAggregates()
    {
        if (_count == 0) return;

        foreach (var stats in _stats.Values)
        {
            double sum = 0, min = double.MaxValue, max = 0;
            for (int i = 0; i < _count; i++)
            {
                int index = (_head - 1 - i + WindowSize) % WindowSize;
                double v = stats.Samples[index];
                sum += v;
                if (v < min) min = v;
                if (v > max) max = v;
            }

            stats.AverageMs = sum / _count;
            stats.MinMs = min == double.MaxValue ? 0 : min;
            stats.MaxMs = max;
        }
    }

    /// <summary>Copies recent frame times (oldest first) into <paramref name="destination"/>; returns the count.</summary>
    public int CopyFrameHistory(Span<float> destination)
    {
        int n = Math.Min(_count, destination.Length);
        for (int i = 0; i < n; i++)
        {
            int index = (_head - n + i + WindowSize) % WindowSize;
            destination[i] = (float)_frameSamples[index];
        }
        return n;
    }

    public SystemStats? Find(string systemName) =>
        _stats.Values.FirstOrDefault(s => string.Equals(s.Name, systemName, StringComparison.OrdinalIgnoreCase));

    public void Reset()
    {
        _stats.Clear();
        Array.Clear(_frameSamples);
        _head = 0;
        _count = 0;
    }
}
