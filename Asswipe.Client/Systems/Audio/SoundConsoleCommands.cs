using System.Globalization;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Systems.Audio;

/// <summary><c>sound</c> (status), <c>sound list</c>, <c>sound play &lt;id&gt; [metres]</c>, <c>sound volume &lt;0..1&gt;</c>,
/// <c>sound threads &lt;n&gt;</c> (until the game closes; to compare the time in the status).</summary>
public sealed class SoundConsoleCommands : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private AudioSettingsSystem _options = default!;
    [Dependency] private AcousticSurfaceSystem _surfaces = default!;

    /// <summary>How far in front of the camera a test sound plays (m) unless told otherwise.</summary>
    private const float DefaultDistance = 3f;

    public override void RegisterSystem() =>
        _console.Commands.Register("sound", "sound [list|play <id> [metres]|volume <0..1>|threads <n>]",
            "What the sound rays make of this place, or play a sound in front of the camera.", Run);

    private static bool Number(string text, out float value) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private void Run(ConsoleContext ctx)
    {
        switch (ctx.Args.Length > 0 ? ctx.Args[0].ToLowerInvariant() : "status")
        {
            case "list":
                ctx.Print(string.Join(", ", Proto.EnumeratePrototypes<SoundPrototype>().Select(s => s.ID).Order()));
                return;
            case "play" when ctx.Args.Length > 1:
                float metres = DefaultDistance;
                if (ctx.Args.Length > 2 && !Number(ctx.Args[2], out metres)) { ctx.Error("The distance must be a number of metres."); return; }
                if (_sound.PlayAhead(metres, ctx.Args[1])) ctx.Success($"Playing {ctx.Args[1]}, {metres:0.#} m ahead.");
                else ctx.Error(_sound.Running ? $"'{ctx.Args[1]}' can't be played: no such sound, or too far away." : "No sound device.");
                return;
            case "volume" when ctx.Args.Length > 1:
                if (!Number(ctx.Args[1], out float volume)) { ctx.Error("The volume must be a number, 0 to 1."); return; }
                _options.Change(s => s.Master = volume);
                ctx.Success($"Volume {_options.Current.Master:0.##}.");
                return;
            case "threads" when ctx.Args.Length > 1:
                if (!int.TryParse(ctx.Args[1], out int threads) || threads < 1) { ctx.Error("The number of threads must be 1 or more."); return; }
                _sound.Workers.Threads = threads;
                ctx.Success($"Sound rays use up to {_sound.Workers.Threads} threads.");
                return;
            case "status":
                var room = _sound.Fan.Room;
                ctx.Print($"Sound {(_sound.Running ? "on" : "off")}, volume {_options.Current.Master:0.##}, {_sound.Mixer.ActiveVoices} playing, {_surfaces.RaysTraced} rays so far.");
                ctx.Print($"Rays take {_sound.RayMilliseconds:0.000} ms a frame, on up to {_sound.Workers.Threads} of {Environment.ProcessorCount} CPU threads.");
                ctx.Print($"Reverb {room.DecayTime.X:0.00} / {room.DecayTime.Y:0.00} / {room.DecayTime.Z:0.00} s (low / mid / high), {room.MeanFreePath:0.0} m between bounces, {room.Openness:P0} open, {_sound.Fan.Planes.Count} flat surfaces.");
                return;
            default:
                ctx.Error("Usage: sound [list|play <id> [metres]|volume <0..1>|threads <n>]");
                return;
        }
    }
}
