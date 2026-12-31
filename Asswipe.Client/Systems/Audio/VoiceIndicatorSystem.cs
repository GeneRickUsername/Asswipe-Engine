using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine.Actions;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Audio;

/// <summary>A small label that says whether the others can hear you right now. PrePhysics / -101: before the widgets are laid out.</summary>
public sealed class VoiceIndicatorSystem : EntitySystem
{
    [Dependency] private VoiceSendSystem _voice = default!;
    [Dependency] private AudioSettingsSystem _options = default!;
    [Dependency] private CommTuneSystem _comm = default!;

    public const string Widget = "VoiceIndicator";
    /// <summary>With the firearm HUD, under every screen.</summary>
    private const int Layer = 5;

    private static readonly Vector4 Live = new(0.35f, 1f, 0.45f, 1f), Idle = new(0.8f, 0.8f, 0.8f, 0.8f), Off = new(1f, 0.4f, 0.35f, 1f);

    private Entity _label = Entity.Null;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -101;

    public override void Update(float deltaTime)
    {
        var channel = _comm.Channel;
        if (!_voice.Wanted && channel == null)
        {
            if (SkeletonHierarchy.IsAlive(_label)) _label.Get<WidgetComponent>().Visible = false;
            return;
        }
        if (!SkeletonHierarchy.IsAlive(_label)) _label = Proto.SpawnWidget(Widget, layer: Layer);
        if (!SkeletonHierarchy.IsAlive(_label)) return;
        _label.Get<WidgetComponent>().Visible = true;
        ref var text = ref _label.Get<WidgetTextComponent>();
        (text.Text, text.Color) = this switch
        {
            _ when !_voice.Wanted => ("", Idle),
            _ when _options.Current.Muted && !_voice.Echo => ($"Muted ({InputActions.Short(GameAction.MuteVoice)})", Off),
            _ when _voice.Failed => ("No microphone", Off),
            _ when _voice.Talking => (_voice.Echo ? "Hearing yourself" : "Talking", Live),
            _ when _options.Current.PushToTalk => ($"Hold {InputActions.Short(GameAction.Talk)} to talk", Idle),
            _ => ("Mic on", Idle),
        };
        if (channel is { } on)
            text.Text += $"{(text.Text.Length > 0 ? "   " : "")}{(on > 0 ? $"Comm channel {on}" : "Comm off")} ({InputActions.Short(GameAction.CommChannel)})";
    }
}
