using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.UI.DevTools;

/// <summary>
/// Feeds the "GpuProfiler" visualizer from <see cref="GpuTimers"/>: live stacked per-pass GPU frame graph,
/// clickable per-pass history graph, sorted pass timing table (Last / Avg / Max / %), and live CPU render-bypass
/// status + toggle. Refreshes at 4 Hz only while open (zero overhead when closed).
/// </summary>
public sealed class GpuProfilerViewSystem : EntitySystem
{
    [Dependency] private GpuTimers _timers = default!;
    [Dependency] private GraphicsSettingsSystem _graphics = default!;
    [Dependency] private UiVisualizerSystem _visualizers = default!;

    public const string VisualizerId = "GpuProfiler";
    private const int MaxRows = 28;
    private const int StackSeries = 8;
    private const int OtherLayer = StackSeries;
    private const string OtherKey = "(other passes)";

    private static readonly Vector4 RowNormal = new(0.09f, 0.09f, 0.10f, 1f);
    private static readonly Vector4 RowSelected = new(0.14f, 0.20f, 0.32f, 1f);
    private static readonly Vector4 TextNormal = new(0.85f, 0.85f, 0.85f, 1f);
    private static readonly Vector4 TextHot = new(1.0f, 0.55f, 0.35f, 1f);

    private static readonly Vector4[] SeriesColors =
    {
        Hex(0x338ced), // blue
        Hex(0xe76624), // orange
        Hex(0x00a888), // aqua
        Hex(0xd28e05), // yellow
        Hex(0xe24d8b), // magenta
        Hex(0x0aac23), // green
        Hex(0x9887ef), // violet
        Hex(0xeb6263), // red
    };
    private static readonly Vector4 OtherColor = Hex(0x6b6b6b);

    private enum SortMode { Average, Last, Max, Name }

    private readonly float[] _stack = new float[(StackSeries + 1) * GpuTimers.WindowSize];
    private readonly Vector4[] _stackColors = new Vector4[StackSeries + 1];
    private readonly string?[] _slotOwner = new string?[StackSeries];
    private readonly Dictionary<GpuTimers.PassStats, float[]> _histories = new(ReferenceEqualityComparer.Instance);
    private readonly List<(GpuTimers.PassStats Stats, float ScreenMax)> _ranked = new();
    private readonly List<Entity> _legendRows = new();
    private readonly List<Entity> _rows = new();
    private readonly List<GpuTimers.PassStats> _sorted = new();
    private readonly float[] _frameSamples = new float[GpuTimers.WindowSize];
    private readonly float[] _passSamples = new float[GpuTimers.WindowSize];
    private readonly Queue<(string Action, Entity Widget)> _pending = new();

    private Entity _window = Entity.Null;
    private string _selected = string.Empty;
    private SortMode _sort = SortMode.Average;
    private float _refreshTimer;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -29;

    public override void Update(float deltaTime)
    {
        if (!_visualizers.TryGetWindow(VisualizerId, out Entity window))
        {
            _window = Entity.Null;
            _rows.Clear();
            _legendRows.Clear();
            _pending.Clear();
            return;
        }

        if (window != _window)
        {
            _window = window;
            _rows.Clear();
            _legendRows.Clear();
            _refreshTimer = 0f;

            string argument = window.Get<UiVisualizerComponent>().Argument;
            if (!string.IsNullOrEmpty(argument)) _selected = argument;
        }

        bool forceRefresh = false;
        while (_pending.Count > 0)
        {
            var (action, widget) = _pending.Dequeue();
            Handle(action, widget);
            forceRefresh = true;
        }

        _refreshTimer -= deltaTime;
        if (_refreshTimer > 0f && !forceRefresh) return;
        _refreshTimer = 0.25f;

        Refresh();
    }

    private void Handle(string action, Entity widget)
    {
        switch (action)
        {
            case "gpuprofiler:select":
                if (widget.IsAlive() && widget.Has<ListRowComponent>())
                {
                    string key = widget.Get<ListRowComponent>().Key;
                    _selected = _selected == key ? string.Empty : key;
                }
                break;
            case "gpuprofiler:sort":
                _sort = (SortMode)(((int)_sort + 1) % 4);
                SetText("SortButton", $"Sort: {_sort switch { SortMode.Average => "avg", SortMode.Last => "last", SortMode.Max => "max", _ => "name" }}");
                break;
            case "gpuprofiler:pause":
                _timers.Enabled = !_timers.Enabled;
                SetText("PauseButton", _timers.Enabled ? "Pause" : "Resume");
                break;
            case "gpuprofiler:reset":
                _timers.Reset();
                _histories.Clear();
                Array.Clear(_slotOwner);
                break;
            case "gpuprofiler:bypass":
                _graphics.Change(s => s.RenderBypass = !s.RenderBypass);
                break;
        }
    }

    private void Refresh()
    {
        bool bypassOn = _graphics.Current.RenderBypass;
        SetText("BypassButton", bypassOn ? "Bypass: ON" : "Bypass: OFF");

        if (!_timers.Supported)
        {
            SetText("Summary", "GPU hardware timestamp queries are not supported on this device.");
            return;
        }

        _timers.ComputeAggregates();

        int frameCount = _timers.CopyFrameHistory(_frameSamples);
        float sum = 0f, max = 0f;
        for (int i = 0; i < frameCount; i++)
        {
            float v = _frameSamples[i];
            if (!float.IsFinite(v)) continue;
            sum += v;
            if (v > max) max = v;
        }
        float avg = frameCount > 0 ? sum / frameCount : 0f;
        float gpuFps = avg > 0.01f ? 1000f / avg : 0f;
        var (bypassPct, computeKeptPct) = _timers.GetBypassStats();
        string bypassNote = bypassOn
            ? (bypassPct > 0.5 ? $"bypass {bypassPct:F0}% (sim {computeKeptPct:F0}%)" : "bypass ready")
            : "bypass off";

        SetText("Summary", $"{gpuFps:F0} gpu fps  avg {avg:F2} ms  max {max:F2} ms  | {bypassNote}  [{_timers.Passes.Count} passes{(_timers.Enabled ? "" : ", paused")}]");
        SetGraph("FrameGraphView", _frameSamples, frameCount);
        UpdateStackedGraph(frameCount);

        _sorted.Clear();
        _sorted.AddRange(_timers.Passes);
        _sorted.Sort(_sort switch
        {
            SortMode.Last => (a, b) => b.LastMs.CompareTo(a.LastMs),
            SortMode.Max => (a, b) => b.MaxMs.CompareTo(a.MaxMs),
            SortMode.Name => (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
            _ => (a, b) => b.AverageMs.CompareTo(a.AverageMs)
        });

        var selected = _selected.Length > 0 ? _timers.Find(_selected) : null;
        if (selected != null)
        {
            int n = selected.CopyHistory(_passSamples, _timers.Head, _timers.SampleCount);
            SetGraph("PassGraph", _passSamples, n);
            SetText("SelectedLabel", $"{selected.Name}: last {selected.LastMs:F2}  avg {selected.AverageMs:F2}  min {selected.MinMs:F2}  max {selected.MaxMs:F2} ms ({selected.PercentOfFrame:F1}%)");
        }
        else
        {
            SetGraph("PassGraph", _passSamples, 0);
            SetText("SelectedLabel", "Click a GPU pass to graph its history");
        }

        Entity container = Proto.FindWidget(_window, "Rows");
        if (!container.IsAlive()) return;

        int shown = Math.Min(_sorted.Count, MaxRows);
        while (_rows.Count < shown)
        {
            Entity row = Proto.SpawnWidget("GpuProfilerRow", parent: container);
            if (row == Entity.Null) break;
            _rows.Add(row);
        }

        for (int i = 0; i < _rows.Count; i++)
        {
            Entity row = _rows[i];
            if (!row.IsAlive()) continue;

            bool used = i < shown;
            row.Get<WidgetComponent>().Visible = used;
            if (!used) continue;

            var stats = _sorted[i];
            ref var listRow = ref row.Get<ListRowComponent>();
            listRow.Index = i;
            listRow.Key = stats.Name;
            listRow.Selected = stats.Name == _selected;

            ref var colors = ref row.Get<WidgetStateColorsComponent>();
            colors.Normal = listRow.Selected ? RowSelected : RowNormal;

            bool hot = stats.AverageMs >= 2.0;
            SetCell(row, "NameCell", stats.Name, hot ? TextHot : TextNormal);
            SetCell(row, "LastCell", stats.LastMs.ToString("F2"), null);
            SetCell(row, "AvgCell", stats.AverageMs.ToString("F2"), null);
            SetCell(row, "MaxCell", stats.MaxMs.ToString("F2"), null);
            SetCell(row, "PercentCell", $"{stats.PercentOfFrame:F1}", null);
        }
    }

    private void UpdateStackedGraph(int frameCount)
    {
        int n = frameCount;
        Array.Clear(_stack);

        _ranked.Clear();
        foreach (var stats in _timers.Passes)
        {
            if (!_histories.TryGetValue(stats, out var history))
            {
                history = new float[GpuTimers.WindowSize];
                _histories[stats] = history;
            }

            int copied = stats.CopyHistory(history, _timers.Head, n);
            float peak = 0f;
            for (int i = 0; i < copied; i++)
                if (float.IsFinite(history[i]) && history[i] > peak) peak = history[i];

            _ranked.Add((stats, peak));
        }

        _ranked.Sort((a, b) => b.ScreenMax.CompareTo(a.ScreenMax));

        int topCount = 0;
        while (topCount < _ranked.Count && topCount < StackSeries && _ranked[topCount].ScreenMax > 0f) topCount++;

        for (int slot = 0; slot < StackSeries; slot++)
        {
            string? owner = _slotOwner[slot];
            if (owner == null) continue;
            bool stillTop = false;
            for (int r = 0; r < topCount; r++)
                if (_ranked[r].Stats.Name == owner) { stillTop = true; break; }
            if (!stillTop) _slotOwner[slot] = null;
        }

        var slotOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int slot = 0; slot < StackSeries; slot++)
            if (_slotOwner[slot] != null) slotOf[_slotOwner[slot]!] = slot;

        for (int r = 0; r < topCount; r++)
        {
            string name = _ranked[r].Stats.Name;
            if (slotOf.ContainsKey(name)) continue;
            int free = Array.IndexOf(_slotOwner, null);
            if (free < 0) break;
            _slotOwner[free] = name;
            slotOf[name] = free;
        }

        float otherPeak = 0f;
        foreach (var (stats, _) in _ranked)
        {
            var history = _histories[stats];
            int layer = slotOf.TryGetValue(stats.Name, out int slot) ? slot : OtherLayer;
            int baseIndex = layer * GpuTimers.WindowSize;
            for (int i = 0; i < n; i++)
                if (float.IsFinite(history[i]) && history[i] > 0f) _stack[baseIndex + i] += history[i];
        }

        for (int i = 0; i < n; i++)
            otherPeak = MathF.Max(otherPeak, _stack[OtherLayer * GpuTimers.WindowSize + i]);

        for (int l = 0; l < StackSeries; l++) _stackColors[l] = SeriesColors[l];
        _stackColors[OtherLayer] = OtherColor;

        Entity graphWidget = Proto.FindWidget(_window, "FrameGraphView");
        if (graphWidget.IsAlive() && graphWidget.Has<WidgetGraphComponent>())
        {
            ref var graph = ref graphWidget.Get<WidgetGraphComponent>();
            graph.StackSamples = _stack;
            graph.StackColors = _stackColors;
            graph.StackLayers = StackSeries + 1;
            graph.StackStride = GpuTimers.WindowSize;
        }

        Entity legend = Proto.FindWidget(_window, "Legend");
        if (!legend.IsAlive()) return;

        int rowsNeeded = topCount + (otherPeak > 0f ? 1 : 0);
        while (_legendRows.Count < rowsNeeded)
        {
            Entity row = Proto.SpawnWidget("GpuProfilerLegendRow", parent: legend);
            if (row == Entity.Null) break;
            _legendRows.Add(row);
        }

        for (int i = 0; i < _legendRows.Count; i++)
        {
            Entity row = _legendRows[i];
            if (!row.IsAlive()) continue;

            bool used = i < rowsNeeded;
            row.Get<WidgetComponent>().Visible = used;
            if (!used) continue;

            bool isOther = i >= topCount;
            string key = isOther ? OtherKey : _ranked[i].Stats.Name;
            Vector4 swatch = isOther ? OtherColor : SeriesColors[slotOf[key]];
            float peak = isOther ? otherPeak : _ranked[i].ScreenMax;
            int otherCount = Math.Max(0, _ranked.Count - topCount);

            ref var listRow = ref row.Get<ListRowComponent>();
            listRow.Index = i;
            listRow.Key = isOther ? string.Empty : key;
            listRow.Selected = !isOther && key == _selected;

            Entity swatchWidget = Proto.FindWidget(row, "Swatch");
            if (swatchWidget.IsAlive() && swatchWidget.Has<WidgetPanelComponent>())
                swatchWidget.Get<WidgetPanelComponent>().Color = swatch;

            SetCell(row, "NameCell", isOther ? $"Other ({otherCount} passes)" : key, listRow.Selected ? TextHot : TextNormal);
            SetCell(row, "MaxCell", $"max {peak:F2} ms", null);
        }
    }

    private static Vector4 Hex(int rgb) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);

    private void SetCell(Entity row, string name, string text, Vector4? color)
    {
        Entity cell = Proto.FindWidget(row, name);
        if (!cell.IsAlive() || !cell.Has<WidgetTextComponent>()) return;

        ref var t = ref cell.Get<WidgetTextComponent>();
        t.Text = text;
        if (color.HasValue) t.Color = color.Value;
    }

    private void SetText(string widgetName, string text)
    {
        Entity widget = Proto.FindWidget(_window, widgetName);
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>())
            widget.Get<WidgetTextComponent>().Text = text;
    }

    private void SetGraph(string widgetName, float[] samples, int count)
    {
        Entity widget = Proto.FindWidget(_window, widgetName);
        if (widget.IsAlive() && widget.Has<WidgetGraphComponent>())
        {
            ref var graph = ref widget.Get<WidgetGraphComponent>();
            graph.Samples = samples;
            graph.SampleCount = count;
        }
    }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("gpuprofiler:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget));
    }
}
