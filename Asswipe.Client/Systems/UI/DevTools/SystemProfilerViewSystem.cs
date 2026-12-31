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
    [Dependency] private Asswipe.Systems.Physics.BepuPhysicsSystem _bepu = default!;
    [Dependency] private Animation.AnimationEvaluationSystem _anim = default!;
    [Dependency] private Vulkan.VulkanRenderSystem _render = default!;
    [Dependency] private Audio.SoundSystem _sound = default!;
    [Dependency] private UiVisualizerSystem _visualizers = default!;

    public const string VisualizerId = "SystemProfiler";
    private const int CompactRows = 12;
    private const int MaxRows = 40;

    private static readonly Vector4 RowNormal = new(0.09f, 0.09f, 0.10f, 1f);
    private static readonly Vector4 RowSelected = new(0.14f, 0.20f, 0.32f, 1f);
    private static readonly Vector4 TextNormal = new(0.85f, 0.85f, 0.85f, 1f);
    private static readonly Vector4 TextHot = new(1.0f, 0.55f, 0.35f, 1f);

    private enum SortMode { Average, Last, Max, Name }

    // --- Stacked frame graph -------------------------------------------------------------------------------
    // Each column is one frame; it stacks the Update() time of the systems with the largest on-screen peak, one
    // colour each, plus an "Other" layer for the rest. Colours are the validated 8-slot categorical palette (dark
    // steps) and stick to a system for as long as it stays in the top set, so a colour never jumps to another system
    // just because the ranking moved. A ninth system folds into "Other" rather than getting a generated hue.

    private const int StackSeries = 8;
    private const int OtherLayer = StackSeries;
    private const string OtherKey = "(other systems)";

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

    private readonly float[] _stack = new float[(StackSeries + 1) * SystemProfiler.WindowSize];
    private readonly Vector4[] _stackColors = new Vector4[StackSeries + 1];
    private readonly string?[] _slotOwner = new string?[StackSeries];
    private readonly Dictionary<SystemProfiler.SystemStats, float[]> _histories = new(ReferenceEqualityComparer.Instance);
    private readonly List<(SystemProfiler.SystemStats Stats, float ScreenMax)> _ranked = new();
    private readonly List<Entity> _legendRows = new();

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
                _histories.Clear();
                Array.Clear(_slotOwner);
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
        UpdateStackedGraph(profiler, frameCount);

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
            SetText("SelectedLabel", selected.Name.StartsWith("AnimationEvaluationSystem", StringComparison.Ordinal)
                ? $"Eval {_anim.EvaluatedRigs} skip {_anim.DeferredRigs} phys {_anim.PhysicsPoses} | 30/15/8 Hz {_anim.NearRigs}/{_anim.MidRigs}/{_anim.FarRigs} | layers {_anim.LayersMs:F2} commit {_anim.CommitMs:F2} IK {_anim.TargetsMs:F2}"
                : selected.Name.StartsWith("VulkanRenderSystem", StringComparison.Ordinal)
                ? $"CPU gather {_render.GatherMs:F2}  wounds + clusters {_render.SurfaceMs:F2}  ocean {_render.OceanMs:F2} ms"
                : selected.Name.StartsWith("SoundSystem", StringComparison.Ordinal)
                ? $"Voices {_sound.PlayingCount}  refreshed {_sound.PathsUpdated}  rays avg {_sound.RayMilliseconds:F2} ms"
                : selected.Name.StartsWith("BepuPhysicsSystem", StringComparison.Ordinal)
                ? $"Bepu {_bepu.ActiveBodies} active  {_bepu.StepsLastFrame} steps drop {_bepu.DroppedSteps}  sim {_bepu.SolverMs:F2}  callbacks {_bepu.CallbackMs:F2}  proxies {_bepu.ProxyMs:F2} ms"
                : $"{selected.Name} ({selected.Phase}): last {selected.LastMs:F3}  avg {selected.AverageMs:F3}  min {selected.MinMs:F3}  max {selected.MaxMs:F3} ms");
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

    /// <summary>Builds the stacked layers for FrameGraphView and refreshes the legend.</summary>
    private void UpdateStackedGraph(SystemProfiler profiler, int frameCount)
    {
        int n = frameCount;
        Array.Clear(_stack);

        // Per-system history aligned with the frame history (oldest first), and the peak among those columns.
        _ranked.Clear();
        foreach (var stats in profiler.Systems)
        {
            if (!_histories.TryGetValue(stats, out var history))
            {
                history = new float[SystemProfiler.WindowSize];
                _histories[stats] = history;
            }

            int copied = stats.CopyHistory(history, profiler.Head, n);
            float peak = 0f;
            for (int i = 0; i < copied; i++)
                if (float.IsFinite(history[i]) && history[i] > peak) peak = history[i];

            _ranked.Add((stats, peak));
        }

        _ranked.Sort((a, b) => b.ScreenMax.CompareTo(a.ScreenMax));

        // Top set: systems that actually show up (peak > 0), at most StackSeries of them.
        int topCount = 0;
        while (topCount < _ranked.Count && topCount < StackSeries && _ranked[topCount].ScreenMax > 0f) topCount++;

        // Sticky colour slots: free the slots of systems that left the top set, then give newcomers the lowest free slot.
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

        // Layers: slot l = palette colour l (stacked bottom-up in slot order), last layer = everything else.
        float otherPeak = 0f;
        foreach (var (stats, _) in _ranked)
        {
            var history = _histories[stats];
            int layer = slotOf.TryGetValue(stats.Name, out int slot) ? slot : OtherLayer;
            int baseIndex = layer * SystemProfiler.WindowSize;
            for (int i = 0; i < n; i++)
                if (float.IsFinite(history[i]) && history[i] > 0f) _stack[baseIndex + i] += history[i];
        }

        for (int i = 0; i < n; i++)
            otherPeak = MathF.Max(otherPeak, _stack[OtherLayer * SystemProfiler.WindowSize + i]);

        for (int l = 0; l < StackSeries; l++) _stackColors[l] = SeriesColors[l];
        _stackColors[OtherLayer] = OtherColor;

        Entity graphWidget = Proto.FindWidget(_window, "FrameGraphView");
        if (graphWidget.IsAlive() && graphWidget.Has<WidgetGraphComponent>())
        {
            ref var graph = ref graphWidget.Get<WidgetGraphComponent>();
            graph.StackSamples = _stack;
            graph.StackColors = _stackColors;
            graph.StackLayers = StackSeries + 1;
            graph.StackStride = SystemProfiler.WindowSize;
        }

        // Legend: one row per coloured system, largest on-screen peak first, then "Other".
        Entity legend = Proto.FindWidget(_window, "Legend");
        if (!legend.IsAlive()) return;

        int rowsNeeded = topCount + (otherPeak > 0f ? 1 : 0);
        while (_legendRows.Count < rowsNeeded)
        {
            Entity row = Proto.SpawnWidget("ProfilerLegendRow", parent: legend);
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

            SetCell(row, "NameCell", isOther ? $"Other ({otherCount} systems)" : $"{key}.Update()", listRow.Selected ? TextHot : TextNormal);
            SetCell(row, "PhaseCell", isOther ? "" : _ranked[i].Stats.Phase.ToString(), null);
            SetCell(row, "MaxCell", $"max {peak:F3} ms", null);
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
