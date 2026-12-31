using Asswipe.Client.Graphics.Vulkan;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics;

/// <summary>
/// How long the graphics card takes for each part of a frame. A part runs from the mark before it to its own. The numbers come a few
/// frames later, once the card is done, so nothing waits for them.
/// </summary>
public sealed unsafe class GpuTimers : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;

    private const int Most = 32;
    /// <summary>Weight of the newest frame.</summary>
    private const double Blend = 0.1;

    private QueryPool _pool;
    private string[][] _names = [];
    private int[] _counts = [];
    private double _tick;
    private uint _frame;
    private readonly Dictionary<string, double> _milliseconds = new();

    /// <summary>Each part and what it takes (ms), smoothed. Empty on a card that can't tell.</summary>
    public IReadOnlyDictionary<string, double> Milliseconds => _milliseconds;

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

    private void Collect()
    {
        int count = _counts[_frame];
        if (count < 2) return;
        var times = stackalloc ulong[count];
        if (_vulkan.Vk.GetQueryPoolResults(_vulkan.Device, _pool, _frame * Most, (uint)count, (nuint)(count * sizeof(ulong)), times, sizeof(ulong), QueryResultFlags.Result64Bit) != Result.Success) return;
        for (int i = 1; i < count; i++)
        {
            double took = times[i] > times[i - 1] ? (times[i] - times[i - 1]) * _tick : 0.0;
            _milliseconds[_names[_frame][i]] = _milliseconds.TryGetValue(_names[_frame][i], out double before) ? before + (took - before) * Blend : took;
        }
    }

    public void Dispose()
    {
        if (_pool.Handle != 0) _vulkan.Vk.DestroyQueryPool(_vulkan.Device, _pool, null);
    }
}
