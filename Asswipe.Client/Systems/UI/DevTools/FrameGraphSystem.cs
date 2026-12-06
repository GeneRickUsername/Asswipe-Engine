using Arch.Core.Extensions;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.UI.DevTools;

/// <summary>
/// Feeds the "FrameGraph" visualizer (F3 / 'graph' command): a bar graph of the last
/// <see cref="SystemProfiler.WindowSize"/> frame times plus FPS / logic / render numbers.
/// Replaces the old DebugOverlay window.
/// </summary>
public sealed class FrameGraphSystem : EntitySystem
{
    [Dependency] private UiVisualizerSystem _visualizers = default!;

    public const string VisualizerId = "FrameGraph";

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -30;

    private readonly float[] _samples = new float[SystemProfiler.WindowSize];
    private float _refreshTimer;

    public override void Update(float deltaTime)
    {
        if (!_visualizers.TryGetWindow(VisualizerId, out Entity window)) return;

        _refreshTimer -= deltaTime;
        if (_refreshTimer > 0f) return;
        _refreshTimer = 0.1f;

        var profiler = Core.SystemRegistry.Profiler;
        int count = profiler.CopyFrameHistory(_samples);

        Entity graph = Proto.FindWidget(window, "Graph");
        if (graph.IsAlive() && graph.Has<WidgetGraphComponent>())
        {
            ref var g = ref graph.Get<WidgetGraphComponent>();
            g.Samples = _samples;
            g.SampleCount = count;
        }

        Entity stats = Proto.FindWidget(window, "Stats");
        if (stats.IsAlive() && stats.Has<WidgetTextComponent>())
            stats.Get<WidgetTextComponent>().Text = Describe(_samples.AsSpan(0, count));
    }

    /// <summary>One-line summary used by the frame graph and the system profiler header.</summary>
    public static string Describe(ReadOnlySpan<float> frames)
    {
        double logic = EngineMetrics.LogicTime.TotalMilliseconds;
        double render = EngineMetrics.RenderTime.TotalMilliseconds;

        if (frames.Length == 0)
            return $"logic {logic:F2} ms  render {render:F2} ms";

        float sum = 0f, max = 0f;
        foreach (float f in frames)
        {
            sum += f;
            max = MathF.Max(max, f);
        }

        float avg = sum / frames.Length;
        double fps = 1000.0 / Math.Max(avg, 0.0001);
        return $"{fps,5:F0} fps  avg {avg:F2}  max {max:F2} ms  (logic {logic:F2} / render {render:F2})";
    }
}
