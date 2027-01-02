using Asswipe.Client.Graphics.Vulkan;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics;

/// <summary>
/// How long the graphics card takes for each part of a frame, with a rolling <see cref="WindowSize"/>-frame history
/// for the live GPU profiler graph (<c>GpuProfiler</c>) and <c>gpu</c> console command. The numbers arrive once the card
/// finishes each in-flight slot, so reading them never stalls the CPU.
/// </summary>
public sealed unsafe class GpuTimers : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;

    public const int WindowSize = 240;
    private const int Most = 32;
    /// <summary>Weight of the newest frame for smoothed text readouts.</summary>
    private const double Blend = 0.1;

    public sealed class PassStats
    {
        public required string Name { get; init; }
        internal readonly double[] Samples = new double[WindowSize];
        internal double CurrentFrameMs;

        public double LastMs { get; internal set; }
        public double AverageMs { get; internal set; }
        public double MinMs { get; internal set; }
        public double MaxMs { get; internal set; }
        public double PercentOfFrame { get; internal set; }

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

    private QueryPool _pool;
    private string[][] _names = [];
    private int[] _counts = [];
    private double _tick;
    private uint _frame;

    private readonly Dictionary<string, double> _milliseconds = new();
    private readonly Dictionary<string, PassStats> _passes = new(StringComparer.Ordinal);
    private readonly double[] _frameTotals = new double[WindowSize];
    private readonly byte[] _bypassRing = new byte[WindowSize]; // 0 = rendered, 1 = bypassed (no compute), 2 = bypassed (compute ran)
    private int _head;
    private int _count;
    private int _bypassHead;
    private int _bypassCount;

    /// <summary>Each part and what it takes (ms), smoothed. Empty on a card that can't tell.</summary>
    public IReadOnlyDictionary<string, double> Milliseconds => _milliseconds;

    /// <summary>Rolling per-pass GPU statistics for the live GPU profiler window.</summary>
    public IReadOnlyCollection<PassStats> Passes => _passes.Values;
    public bool Enabled { get; set; } = true;
    public int SampleCount => _count;
    public int Head => _head;
    public double LastTotalMs { get; private set; }
    public bool Supported => _pool.Handle != 0;

    public void Initialize(uint framesInFlight)
    {
        _vulkan.Vk.GetPhysicalDeviceProperties(_vulkan.PhysicalDevice, out var card);
        if (!card.Limits.TimestampComputeAndGraphics) return;
        _tick = card.Limits.TimestampPeriod * 1e-6;
        QueryPoolCreateInfo info = new() { SType = StructureType.QueryPoolCreateInfo, QueryType = QueryType.Timestamp, QueryCount = framesInFlight * Most };
        if (_vulkan.Vk.CreateQueryPool(_vulkan.Device, &info, null, out _pool) != Result.Success) return;
        _names = Enumerable.Range(0, (int)framesInFlight).Select(_ => new string[Most]).ToArray();
        _counts = new int[framesInFlight];
    }

    /// <summary>Starts a frame. The card is done with the one that used this index before.</summary>
    public void Begin(CommandBuffer cmd, uint frameIndex)
    {
        if (_pool.Handle == 0) return;
        _frame = frameIndex % (uint)_counts.Length;
        Collect();
        _counts[_frame] = 0;
        _vulkan.Vk.CmdResetQueryPool(cmd, _pool, _frame * Most, Most);
        Mark(cmd, string.Empty);
    }

    /// <summary>Everything recorded since the last mark was this part.</summary>
    public void Mark(CommandBuffer cmd, string part)
    {
        if (_pool.Handle == 0 || _counts[_frame] >= Most) return;
        int at = _counts[_frame]++;
        _names[_frame][at] = part;
        _vulkan.Vk.CmdWriteTimestamp(cmd, PipelineStageFlags.BottomOfPipeBit, _pool, _frame * Most + (uint)at);
    }

    /// <summary>Records whether a CPU tick submitted a full render frame or bypassed graphics while the GPU was busy.</summary>
    public void RecordRenderDecision(bool rendered, bool ranComputeBypass = false)
    {
        if (!Enabled) return;
        _bypassRing[_bypassHead] = rendered ? (byte)0 : (ranComputeBypass ? (byte)2 : (byte)1);
        _bypassHead = (_bypassHead + 1) % WindowSize;
        _bypassCount = Math.Min(_bypassCount + 1, WindowSize);
    }

    /// <summary>Returns the recent bypass share (0..100%) and how many bypassed ticks still ran simulation compute.</summary>
    public (double BypassPercent, double ComputeKeptPercent) GetBypassStats()
    {
        if (_bypassCount == 0) return (0.0, 0.0);
        int bypassed = 0, computeKept = 0;
        for (int i = 0; i < _bypassCount; i++)
        {
            byte v = _bypassRing[i];
            if (v != 0)
            {
                bypassed++;
                if (v == 2) computeKept++;
            }
        }
        return (bypassed * 100.0 / _bypassCount, bypassed > 0 ? computeKept * 100.0 / bypassed : 100.0);
    }

    private void Collect()
    {
        int count = _counts[_frame];
        if (count < 2) return;
        var times = stackalloc ulong[count];
        if (_vulkan.Vk.GetQueryPoolResults(_vulkan.Device, _pool, _frame * Most, (uint)count, (nuint)(count * sizeof(ulong)), times, sizeof(ulong), QueryResultFlags.Result64Bit) != Result.Success) return;

        double total = 0.0;
        for (int i = 1; i < count; i++)
        {
            string name = _names[_frame][i];
            double took = times[i] > times[i - 1] ? (times[i] - times[i - 1]) * _tick : 0.0;
            if (!double.IsFinite(took) || took < 0.0 || took > 500.0) took = 0.0;
            total += took;
            _milliseconds[name] = _milliseconds.TryGetValue(name, out double before) ? before + (took - before) * Blend : took;

            if (Enabled)
            {
                if (!_passes.TryGetValue(name, out var stats))
                {
                    stats = new PassStats { Name = name };
                    _passes[name] = stats;
                }
                stats.CurrentFrameMs += took;
            }
        }

        if (!Enabled) return;

        LastTotalMs = total;
        _frameTotals[_head] = total;
        foreach (var stats in _passes.Values)
        {
            stats.Samples[_head] = stats.CurrentFrameMs;
            stats.LastMs = stats.CurrentFrameMs;
            stats.PercentOfFrame = total > 1e-4 ? stats.CurrentFrameMs / total * 100.0 : 0.0;
            stats.CurrentFrameMs = 0.0;
        }
        _head = (_head + 1) % WindowSize;
        _count = Math.Min(_count + 1, WindowSize);
    }

    public void ComputeAggregates()
    {
        if (_count == 0) return;
        foreach (var stats in _passes.Values)
        {
            double sum = 0.0, min = double.MaxValue, max = 0.0;
            for (int i = 0; i < _count; i++)
            {
                int index = (_head - 1 - i + WindowSize) % WindowSize;
                double v = stats.Samples[index];
                sum += v;
                if (v < min) min = v;
                if (v > max) max = v;
            }
            stats.AverageMs = sum / _count;
            stats.MinMs = min == double.MaxValue ? 0.0 : min;
            stats.MaxMs = max;
        }
    }

    public int CopyFrameHistory(Span<float> destination)
    {
        int n = Math.Min(_count, destination.Length);
        for (int i = 0; i < n; i++)
        {
            int index = (_head - n + i + WindowSize) % WindowSize;
            destination[i] = (float)_frameTotals[index];
        }
        return n;
    }

    public PassStats? Find(string passName) =>
        _passes.Values.FirstOrDefault(p => string.Equals(p.Name, passName, StringComparison.OrdinalIgnoreCase));

    public void Reset()
    {
        _passes.Clear();
        Array.Clear(_frameTotals);
        Array.Clear(_bypassRing);
        _head = 0;
        _count = 0;
        _bypassHead = 0;
        _bypassCount = 0;
        LastTotalMs = 0.0;
    }

    public void Dispose()
    {
        if (_pool.Handle != 0) _vulkan.Vk.DestroyQueryPool(_vulkan.Device, _pool, null);
    }
}
