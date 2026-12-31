using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.UI.Screens;

/// <summary>
/// Drives Options > Graphics ("GraphicsMenu" screen): the quality, the <see cref="GraphicsSettings.Limits"/>, and a switch for each of <see cref="GraphicsSettings.Effects"/>.
/// Everything applies and is saved as it is changed.
/// </summary>
public sealed class GraphicsMenuSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private GraphicsSettingsSystem _settings = default!;

    public const string ScreenId = "GraphicsMenu";
    private const string Prefix = "graphics:", Quality = "quality";

    private static readonly Vector4 On = new(0.16f, 0.30f, 0.20f, 1f), Off = new(0.20f, 0.20f, 0.20f, 1f);

    private readonly Dictionary<string, Entity> _switches = new();
    private readonly Queue<string> _pending = new();
    private Entity _root = Entity.Null;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -55; // like AudioMenuSystem, before UiScreenSystem

    public override void Update(float deltaTime)
    {
        if (_screens.CurrentScreen != ScreenId || !_screens.CurrentRoot.IsAlive())
        {
            _root = Entity.Null;
            _pending.Clear();
            return;
        }
        if (_root != _screens.CurrentRoot) Attach(_screens.CurrentRoot);
        while (_pending.TryDequeue(out string? id)) Press(id);
        Refresh();
    }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith(Prefix, StringComparison.Ordinal)) _pending.Enqueue(ev.Action[Prefix.Length..]);
    }

    private void Attach(Entity root)
    {
        _root = root;
        _switches.Clear();
        var list = Proto.FindWidget(root, "SwitchList");
        AddRow(list, Quality, "Quality");
        foreach (var limit in GraphicsSettings.Limits) AddRow(list, limit.Id, limit.Label);
        foreach (var effect in GraphicsSettings.Effects) AddRow(list, effect.Id, effect.Label);
    }

    private void AddRow(Entity list, string id, string label)
    {
        var row = Proto.SpawnWidget("SwitchRow", parent: list);
        SetText(Proto.FindWidget(row, "Name"), label);
        var button = Proto.FindWidget(row, "Switch");
        if (!button.IsAlive()) return;
        button.Get<WidgetClickActionComponent>().Action = Prefix + id;
        _switches[id] = button;
    }

    private void Press(string id)
    {
        if (id == Quality)
            _settings.Change(s => s.Quality = s.Quality == GraphicsQuality.Low ? GraphicsQuality.Medium : GraphicsQuality.Low);
        else if (GraphicsSettings.Effects.FirstOrDefault(e => e.Id == id) is { } effect)
            _settings.Change(s => effect.Set(s, !effect.Get(s)));
        else if (GraphicsSettings.Limits.FirstOrDefault(l => l.Id == id) is { } limit)
            _settings.Change(limit.Next);
    }

    private void Refresh()
    {
        var now = _settings.Current;
        if (_switches.TryGetValue(Quality, out var quality)) SetText(quality, now.Quality.ToString());
        foreach (var limit in GraphicsSettings.Limits) if (_switches.TryGetValue(limit.Id, out var number)) SetText(number, limit.Shown(now));
        foreach (var effect in GraphicsSettings.Effects)
        {
            if (!_switches.TryGetValue(effect.Id, out var button) || !button.IsAlive()) continue;
            bool on = effect.Get(now);
            SetText(button, on ? "On" : "Off");
            if (button.Has<WidgetStateColorsComponent>()) button.Get<WidgetStateColorsComponent>().Normal = on ? On : Off;
        }
        SetText(Proto.FindWidget(_root, "StatusLabel"), now.Quality == GraphicsQuality.Low
            ? "Low: fewer lamps throw shadows, and simpler reflections."
            : "Medium: every lamp throws shadows, and ray traced reflections.");
    }

    private static void SetText(Entity widget, string text)
    {
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>()) widget.Get<WidgetTextComponent>().Text = text;
    }
}
