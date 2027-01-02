using System.Globalization;
using Asswipe.Client.Graphics;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems;

/// <summary>The player's graphics choices, and the console commands <c>graphics</c>, <c>gpu</c>, and <c>gpugraph</c>.</summary>
public sealed class GraphicsSettingsSystem : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private GpuTimers _timers = default!;

    private const string Usage = "graphics [low|medium | <effect> on|off | <limit> <number>]";
    private GraphicsSettings? _current;

    public GpuTimers Timers => _timers;

    public GraphicsSettings Current => _current ??= GraphicsSettings.Load(LogWarning);

    /// <summary>Changes them and saves them. The next frame is drawn with the change.</summary>
    public void Change(Action<GraphicsSettings> change)
    {
        change(Current);
        Current.Save(LogWarning);
    }

    public override void RegisterSystem()
    {
        _console.Commands.Register("graphics", Usage, "How much the graphics card has to do. Low: only the sun and the two strongest lamps at each place throw shadows, bounced light takes twice as long to follow a change, and mirrors show only the light from each side. Effects: " + string.Join(", ", GraphicsSettings.Effects.Select(e => e.Id)) + ". Limits: " + string.Join(", ", GraphicsSettings.Limits.Select(l => $"{l.Id} {l.Least} to {l.Most}")) + $" ({GraphicsSettings.Unlimited}: no limit).", ctx =>
        {
            if (ctx.Args.Length > 1 && GraphicsSettings.Effects.FirstOrDefault(e => e.Id == ctx.Args[0].ToLowerInvariant()) is { } effect && ctx.Args[1].ToLowerInvariant() is ("on" or "off") and var state)
                Change(s => effect.Set(s, state == "on"));
            else if (ctx.Args.Length > 1 && GraphicsSettings.Limits.FirstOrDefault(l => l.Id == ctx.Args[0].ToLowerInvariant()) is { } limit && int.TryParse(ctx.Args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                Change(s => limit.Set(s, number));
            else if (ctx.Args.Length > 0)
            {
                if (!Enum.TryParse(ctx.Args[0], true, out GraphicsQuality quality) || !Enum.IsDefined(quality))
                {
                    ctx.Error("Usage: " + Usage);
                    return;
                }
                Change(s => s.Quality = quality);
            }
            ctx.Print($"Graphics: {Current.Quality}. " + string.Join(", ", GraphicsSettings.Effects.Select(e => $"{e.Id} {(e.Get(Current) ? "on" : "off")}")) + ", " + string.Join(", ", GraphicsSettings.Limits.Select(l => $"{l.Id} {l.Shown(Current).ToLowerInvariant()}")) + ".");
        });
        _console.Commands.Register("gpu", "gpu [graph]", "How long the graphics card takes for each part of a frame ('gpu graph' opens the live GPU profiler graph).", ctx =>
        {
            if (ctx.Args.Length > 0 && ctx.Args[0].ToLowerInvariant() is "graph" or "g" or "ui" or "profiler")
            {
                UiRequests.ToggleVisualizer(Core.World, GpuProfilerViewSystem.VisualizerId, ctx.Rest(1));
                return;
            }
            if (_timers.Milliseconds.Count == 0) { ctx.Error("This graphics card doesn't say."); return; }
            foreach (var (part, took) in _timers.Milliseconds.OrderByDescending(p => p.Value))
                ctx.Print(string.Create(CultureInfo.InvariantCulture, $"{took,7:0.00} ms  {part}"));
            ctx.Print(string.Create(CultureInfo.InvariantCulture, $"{_timers.Milliseconds.Values.Sum(),7:0.00} ms  all of it  (use 'gpu graph' for live graph)"));
        });
        _console.Commands.Register("gpugraph", "gpugraph [pass]", "Toggle the live GPU profiler graph window.",
            ctx => UiRequests.ToggleVisualizer(Core.World, GpuProfilerViewSystem.VisualizerId, ctx.Rest(0)), "gpuprofiler", "gpug");
    }
}
