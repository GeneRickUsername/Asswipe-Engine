using System.Globalization;
using Asswipe.Client.Graphics;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems;

/// <summary>The player's graphics choices, and the console commands <c>graphics</c> and <c>gpu</c>.</summary>
public sealed class GraphicsSettingsSystem : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private GpuTimers _timers = default!;

    private GraphicsSettings? _current;

    private static readonly Dictionary<string, (Func<GraphicsSettings, bool> Get, Action<GraphicsSettings, bool> Set)> Effects = new()
    {
        ["reflections"] = (s => s.Reflections, (s, on) => s.Reflections = on), ["halos"] = (s => s.LampHalos, (s, on) => s.LampHalos = on),
        ["bloom"] = (s => s.Bloom, (s, on) => s.Bloom = on), ["flares"] = (s => s.LensFlares, (s, on) => s.LensFlares = on),
        ["focus"] = (s => s.DepthOfField, (s, on) => s.DepthOfField = on), ["heat"] = (s => s.HeatHaze, (s, on) => s.HeatHaze = on),
        ["fxaa"] = (s => s.SmoothEdges, (s, on) => s.SmoothEdges = on)
    };

    public GpuTimers Timers => _timers;

    public GraphicsSettings Current => _current ??= GraphicsSettings.Load(LogWarning);

    public override void RegisterSystem()
    {
        _console.Commands.Register("graphics", "graphics [low|medium | <effect> on|off]", "How much the graphics card has to do. Low: only the sun and the two strongest lamps at each place throw shadows, bounced light takes twice as long to follow a change, and mirrors show only the light from each side. Effects: " + string.Join(", ", Effects.Keys) + ".", ctx =>
        {
            if (ctx.Args.Length > 1 && Effects.TryGetValue(ctx.Args[0].ToLowerInvariant(), out var effect) && ctx.Args[1].ToLowerInvariant() is ("on" or "off") and var state)
            {
                effect.Set(Current, state == "on");
                Current.Save(LogWarning);
            }
            else if (ctx.Args.Length > 0)
            {
                if (!Enum.TryParse(ctx.Args[0], true, out GraphicsQuality quality) || !Enum.IsDefined(quality))
                {
                    ctx.Error("Usage: graphics [low|medium | <effect> on|off]");
                    return;
                }
                Current.Quality = quality;
                Current.Save(LogWarning);
            }
            ctx.Print($"Graphics: {Current.Quality}. " + string.Join(", ", Effects.Select(e => $"{e.Key} {(e.Value.Get(Current) ? "on" : "off")}")) + ".");
        });
        _console.Commands.Register("gpu", "gpu", "How long the graphics card takes for each part of a frame.", ctx =>
        {
            if (_timers.Milliseconds.Count == 0) { ctx.Error("This graphics card doesn't say."); return; }
            foreach (var (part, took) in _timers.Milliseconds.OrderByDescending(p => p.Value))
                ctx.Print(string.Create(CultureInfo.InvariantCulture, $"{took,7:0.00} ms  {part}"));
            ctx.Print(string.Create(CultureInfo.InvariantCulture, $"{_timers.Milliseconds.Values.Sum(),7:0.00} ms  all of it"));
        });
    }
}
