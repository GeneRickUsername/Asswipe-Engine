using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.UI.DevTools;

/// <summary>
/// Feeds the "SystemProfiler" visualizer from <see cref="SystemProfiler"/>: systems ranked by average (or last /
/// max / name) tick time with phase and share of the frame, a frame-time graph, and a per-system graph for the
/// clicked row. Rows are pooled <c>ProfilerRow</c> widgets whose <see cref="ListRowComponent.Key"/> is the system name.
/// </summary>
public sealed class SystemProfilerViewSystem : EntitySystem
{
    [Dependency] private UiVisualizerSystem _visualizers = default!;

    public const string VisualizerId = "SystemProfiler";
    private const int CompactRows = 12;
    private const int MaxRows = 40;

    private static readonly Vector4 RowNormal = new(0.09f, 0.09f, 0.10f, 1f);
    private static readonly Vector4 RowSelected = new(0.14f, 0.20f, 0.32f, 1f);
    private static readonly Vector4 TextNormal = new(0.85f, 0.85f, 0.85f, 1f);
    private static readonly Vector4 TextHot = new(1.0f, 0.55f, 0.35f, 1f);

    private enum SortMode { Average, Last, Max, Name }

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -30;

    private Entity _window = Entity.Null;
    private readonly List<Entity> _rows = new();
    private readonly List<SystemProfiler.SystemStats> _sorted = new();
    private readonly float[] _frameSamples = new float[SystemProfiler.WindowSize];
    private readonly float[] _systemSamples = new float[SystemProfiler.WindowSize];

    private string _selected = string.Empty;
    private SortMode _sort = SortMode.Average;
    private bool _showAll;
    private float _refreshTimer;
    private readonly Queue<(string Action, Entity Widget)> _pending = new();

    public override void Update(float deltaTime)
    {
        if (!_visualizers.TryGetWindow(VisualizerId, out Entity window))
        {
            _window = Entity.Null;
            _rows.Clear();
            _pending.Clear();
            return;
        }

        if (window != _window)
        {
            _window = window;
            _rows.Clear();
            _refreshTimer = 0f;

            // 'profiler <SystemName>' opens with that system selected.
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
        var profiler = Core.SystemRegistry.Profiler;

        switch (action)
        {
            case "profiler:select":
                if (widget.IsAlive() && widget.Has<ListRowComponent>())
                {
                    string key = widget.Get<ListRowComponent>().Key;
                    _selected = _selected == key ? string.Empty : key;
                }
                break;
            case "profiler:sort":
                _sort = (SortMode)(((int)_sort + 1) % 4);
                SetText("SortButton", $"Sort: {_sort switch { SortMode.Average => "avg", SortMode.Last => "last", SortMode.Max => "max", _ => "name" }}");
                break;
            case "profiler:pause":
                profiler.Enabled = !profiler.Enabled;
                SetText("PauseButton", profiler.Enabled ? "Pause" : "Resume");
                break;
            case "profiler:reset":
                profiler.Reset();
                break;
            case "profiler:more":
                _showAll = !_showAll;
                SetText("MoreButton", _showAll ? "Show top 12" : "Show all");
                break;
        }
    }

    private void Refresh()
    {
        var profiler = Core.SystemRegistry.Profiler;
        profiler.ComputeAggregates();

        // Header + frame graph
        int frameCount = profiler.CopyFrameHistory(_frameSamples);
        SetText("Summary", $"{FrameGraphSystem.Describe(_frameSamples.AsSpan(0, frameCount))}  [{profiler.Systems.Count} systems{(profiler.Enabled ? "" : ", paused")}]");
        SetGraph("FrameGraphView", _frameSamples, frameCount);

        // Rank
        _sorted.Clear();
        _sorted.AddRange(profiler.Systems);
        _sorted.Sort(_sort switch
        {
            SortMode.Last => (a, b) => b.LastMs.CompareTo(a.LastMs),
            SortMode.Max => (a, b) => b.MaxMs.CompareTo(a.MaxMs),
            SortMode.Name => (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
            _ => (a, b) => b.AverageMs.CompareTo(a.AverageMs)
        });

        // Selected system graph
        var selected = _selected.Length > 0 ? profiler.Find(_selected) : null;
        if (selected != null)
        {
            int n = selected.CopyHistory(_systemSamples, profiler.Head, profiler.SampleCount);
            SetGraph("SystemGraph", _systemSamples, n);
            SetText("SelectedLabel", $"{selected.Name} ({selected.Phase}): last {selected.LastMs:F3}  avg {selected.AverageMs:F3}  min {selected.MinMs:F3}  max {selected.MaxMs:F3} ms");
        }
        else
        {
            SetGraph("SystemGraph", _systemSamples, 0);
            SetText("SelectedLabel", "Click a system to graph it");
        }

        // Rows
        Entity container = Proto.FindWidget(_window, "Rows");
        if (!container.IsAlive()) return;

        int shown = Math.Min(_sorted.Count, _showAll ? MaxRows : CompactRows);
        while (_rows.Count < shown)
        {
            Entity row = Proto.SpawnWidget("ProfilerRow", parent: container);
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

            bool hot = stats.AverageMs >= 1.0;
            SetCell(row, "NameCell", stats.Name, hot ? TextHot : TextNormal);
            SetCell(row, "PhaseCell", stats.Phase.ToString(), null);
            SetCell(row, "LastCell", stats.LastMs.ToString("F3"), null);
            SetCell(row, "AvgCell", stats.AverageMs.ToString("F3"), null);
            SetCell(row, "MaxCell", stats.MaxMs.ToString("F3"), null);
            SetCell(row, "PercentCell", $"{stats.PercentOfFrame:F1}", null);
        }
    }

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
        if (!widget.IsAlive() || !widget.Has<WidgetGraphComponent>()) return;

        ref var graph = ref widget.Get<WidgetGraphComponent>();
        graph.Samples = samples;
        graph.SampleCount = count;
    }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("profiler:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget));
    }
}
