using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Audio;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Audio;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.UI.Screens;

/// <summary>
/// Drives Options > Audio ("AudioMenu" screen): a slider per volume, the speaker and microphone to use, how voice chat
/// listens, and a test that plays your own voice back. Everything applies and is saved as it is changed.
/// </summary>
public sealed class AudioMenuSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private AudioSettingsSystem _settings = default!;
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private VoiceSendSystem _voice = default!;

    public const string ScreenId = "AudioMenu";
    private const string Prefix = "audio:";
    /// <summary>The quietest level (dB) the meter shows.</summary>
    private const float MeterFloor = -60f;

    private sealed record Volume(string Id, string Label, float Max, Func<AudioSettings, float> Get, Action<AudioSettings, float> Set);

    private static readonly Volume[] Volumes =
    [
        new("master", "Everything", 1f, s => s.Master, (s, v) => s.Master = v),
        new("effects", "Sound effects", 1f, s => s.Effects, (s, v) => s.Effects = v),
        new("voices", "Other players' voices", AudioSettings.MaxBoost, s => s.Voices, (s, v) => s.Voices = v),
        new("microphone", "Your microphone", AudioSettings.MaxBoost, s => s.Microphone, (s, v) => s.Microphone = v),
    ];

    private static readonly Vector4 Problem = new(1f, 0.5f, 0.4f, 1f), Hint = new(0.70f, 0.70f, 0.74f, 1f);

    private readonly Dictionary<string, Entity> _sliders = new();
    private readonly Queue<string> _pending = new();
    private IReadOnlyList<string> _outputs = [], _microphones = [];
    private Entity _root = Entity.Null, _output = Entity.Null, _microphone = Entity.Null;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -55; // like ControlsMenuSystem, before UiScreenSystem

    public override void Update(float deltaTime)
    {
        if (_screens.CurrentScreen != ScreenId || !_screens.CurrentRoot.IsAlive())
        {
            if (_root != Entity.Null)
            {
                _root = Entity.Null;
                _voice.Echo = false;
            }
            _pending.Clear();
            return;
        }
        if (_root != _screens.CurrentRoot) Attach(_screens.CurrentRoot);
        while (_pending.TryDequeue(out string? action)) Handle(action);
        Refresh();
    }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith(Prefix, StringComparison.Ordinal)) _pending.Enqueue(ev.Action[Prefix.Length..]);
    }

    [Event]
    public void OnSlider(ref WidgetSliderEvent ev)
    {
        if (!ev.Action.StartsWith(Prefix, StringComparison.Ordinal)) return;
        string id = ev.Action[Prefix.Length..];
        float value = ev.Value;
        if (Volumes.FirstOrDefault(v => v.Id == id) is { } volume) _settings.Change(s => volume.Set(s, value), save: ev.Done);
    }

    private void Attach(Entity root)
    {
        _root = root;
        _sliders.Clear();
        var list = Proto.FindWidget(root, "SliderList");
        foreach (var volume in Volumes)
        {
            var row = Proto.SpawnWidget("SliderRow", parent: list);
            SetText(Proto.FindWidget(row, "Name"), volume.Label);
            var slider = Proto.FindWidget(row, "Slider");
            if (!slider.IsAlive()) continue;
            ref var bar = ref slider.Get<WidgetSliderComponent>();
            bar.Action = Prefix + volume.Id;
            bar.Max = volume.Max;
            _sliders[volume.Id] = row;
        }
        var devices = Proto.FindWidget(root, "DeviceList");
        _output = DeviceRow(devices, "Speakers", "output");
        _microphone = DeviceRow(devices, "Microphone", "microphone");
        ListDevices();
    }

    private Entity DeviceRow(Entity list, string label, string id)
    {
        var row = Proto.SpawnWidget("DeviceRow", parent: list);
        SetText(Proto.FindWidget(row, "Name"), label);
        SetAction(Proto.FindWidget(row, "Previous"), $"{Prefix}{id}:previous");
        SetAction(Proto.FindWidget(row, "Next"), $"{Prefix}{id}:next");
        return row;
    }

    private void ListDevices()
    {
        try
        {
            _outputs = AudioDevices.Outputs();
            _microphones = AudioDevices.Microphones();
        }
        catch (Exception ex) { LogWarning($"Could not list sound devices: {ex.Message}"); }
    }

    private void Handle(string action)
    {
        int step = action.EndsWith(":next", StringComparison.Ordinal) ? 1 : -1;
        switch (action.Split(':')[0])
        {
            case "output":
                ListDevices();
                _settings.Change(s => s.OutputDevice = Neighbour(_outputs, s.OutputDevice, step));
                break;
            case "microphone":
                ListDevices();
                _settings.Change(s => s.MicrophoneDevice = Neighbour(_microphones, s.MicrophoneDevice, step));
                break;
            case "mute": _settings.Change(s => s.Muted = !s.Muted); break;
            case "mode": _settings.Change(s => s.PushToTalk = !s.PushToTalk); break;
            case "test": _voice.Echo = !_voice.Echo; break;
        }
    }

    /// <summary>The device before or after one, going round, with the system's default (empty) at the start.</summary>
    public static string Neighbour(IReadOnlyList<string> devices, string current, int step)
    {
        int count = devices.Count + 1, at = 0;
        for (int i = 0; i < devices.Count; i++)
            if (devices[i] == current) at = i + 1;
        at = ((at + step) % count + count) % count;
        return at == 0 ? string.Empty : devices[at - 1];
    }

    private void Refresh()
    {
        var now = _settings.Current;
        foreach (var volume in Volumes)
        {
            if (!_sliders.TryGetValue(volume.Id, out var row) || !row.IsAlive()) continue;
            float value = volume.Get(now);
            ref var bar = ref Proto.FindWidget(row, "Slider").Get<WidgetSliderComponent>();
            if (!bar.IsSliding) bar.Value = value;
            SetText(Proto.FindWidget(row, "Value"), $"{value * 100f:0}%");
        }
        SetText(Proto.FindWidget(_output, "Device"), Describe(_outputs, now.OutputDevice));
        SetText(Proto.FindWidget(_microphone, "Device"), Describe(_microphones, now.MicrophoneDevice));
        SetText(Proto.FindWidget(_root, "MuteButton"), now.Muted ? "Microphone: muted" : "Microphone: on");
        SetText(Proto.FindWidget(_root, "ModeButton"), now.PushToTalk ? $"Talk: hold {InputActions.Short(GameAction.Talk)}" : "Talk: open mic");
        SetText(Proto.FindWidget(_root, "TestButton"), _voice.Echo ? "Stop test" : "Test voice");

        var level = Proto.FindWidget(_root, "LevelFill");
        if (level.IsAlive()) level.Get<WidgetRectComponent>().AnchorMax.X = _voice.Echo ? Math.Clamp(1f - _voice.Level / MeterFloor, 0f, 1f) : 0f;

        var status = Proto.FindWidget(_root, "StatusLabel");
        var (text, color) = !_sound.Running ? ("No working speakers.", Problem)
            : _voice.Echo && _voice.Failed ? ("No working microphone.", Problem)
            : _voice.Echo ? ("Say something and you will hear it. Only you can.", Hint)
            : ("Wear headphones for the voice test, or it may squeal.", Hint);
        SetText(status, text);
        if (status.IsAlive()) status.Get<WidgetTextComponent>().Color = color;
    }

    private static string Describe(IReadOnlyList<string> devices, string name) =>
        name.Length == 0 ? "System default" : devices.Contains(name) ? name : name + " (not found, using default)";

    private static void SetText(Entity widget, string text)
    {
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>()) widget.Get<WidgetTextComponent>().Text = text;
    }

    private static void SetAction(Entity widget, string action)
    {
        if (widget.IsAlive() && widget.Has<WidgetClickActionComponent>()) widget.Get<WidgetClickActionComponent>().Action = action;
    }
}
