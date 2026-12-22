using System.Globalization;
using Asswipe.Client.Audio;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Audio;

/// <summary><c>voice</c>: how voice chat is doing, and its settings.</summary>
public sealed class VoiceConsoleCommands : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private VoiceSendSystem _voice = default!;
    [Dependency] private AudioSettingsSystem _options = default!;
    [Dependency] private VoicePlaybackSystem _playback = default!;

    private const string Usage = "voice [on|off|open|push|echo|volume <0..2>|devices|device <name|default>]";

    public override void RegisterSystem() =>
        _console.Commands.Register("voice", Usage,
            "Voice chat: on/off, talk by speaking (open) or by holding a key (push), hear yourself (echo), or pick a microphone.", Run);

    private void Run(ConsoleContext ctx)
    {
        switch (ctx.Args.Length > 0 ? ctx.Args[0].ToLowerInvariant() : "status")
        {
            case "on": _options.Change(s => s.Muted = false); break;
            case "off": _options.Change(s => s.Muted = true); break;
            case "open": _options.Change(s => s.PushToTalk = false); break;
            case "push": _options.Change(s => s.PushToTalk = true); break;
            case "echo":
                _voice.Echo = !_voice.Echo;
                ctx.Success(_voice.Echo ? "You hear yourself from ahead, and nobody else hears you. Type voice echo again to stop." : "Echo off.");
                return;
            case "volume" when ctx.Args.Length > 1:
                if (!float.TryParse(ctx.Args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float volume) || volume is not (>= 0f and <= 2f))
                {
                    ctx.Error("The volume must be a number, 0 to 2.");
                    return;
                }
                _options.Change(s => s.Voices = volume);
                break;
            case "devices":
                try
                {
                    var names = AudioDevices.Microphones();
                    ctx.Print(names.Count > 0 ? string.Join('\n', names) : "No microphones found.");
                }
                catch (Exception ex) { ctx.Error($"Can't list microphones: {ex.Message}"); }
                return;
            case "device" when ctx.Args.Length > 1:
                string name = ctx.Rest(1);
                _options.Change(s => s.MicrophoneDevice = name.Equals("default", StringComparison.OrdinalIgnoreCase) ? string.Empty : name);
                break;
            case "status": break;
            default: ctx.Error("Usage: " + Usage); return;
        }
        var now = _options.Current;
        ctx.Print($"Voice {(now.Muted ? "muted" : now.PushToTalk ? $"while {InputActions.Short(GameAction.Talk)} is held" : "whenever you speak")}, " +
                  $"others at {now.Voices:0.##}, microphone: {(now.MicrophoneDevice.Length > 0 ? now.MicrophoneDevice : "default")}{(_voice.Failed ? " (not working)" : "")}. " +
                  $"Heard {_playback.Speakers} lately.");
    }
}
