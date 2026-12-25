using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// A close look at the screen of a device in hand (<see cref="GameAction.UseDevice"/>, I): its picture comes out of the glass
/// (<see cref="PageScreenViewSystem.Lifted"/>), where the mouse can touch it, and what is typed goes to it, so everything still
/// runs over the device's own wires. While the device is up to the eyes (<see cref="Inventory.CloseLook.CloseLookSystem"/>), the same goes on on
/// the glass itself. Offline only, like boards.
/// </summary>
public sealed class DevicePanelSystem : EntitySystem
{
    [Dependency] private AltClickSystem _clicks = default!;
    [Dependency] private PageScreenViewSystem _view = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -79; // after the widgets know what the mouse is on, before anything else takes Escape

    private static readonly QueryDescription Screens = new QueryDescription().WithAll<PageScreenComponent, MachineIndicatorComponent>();
    private Entity _screen = Entity.Null;
    private TypingBar? _bar;
    private bool _typing, _onGlass;

    public bool IsOpen => _bar is { IsOpen: true };

    [Event]
    public void OnEnter(ref WidgetTextSubmittedEvent ev)
    {
        if (IsOpen && _screen.IsAlive()) _bar!.Submit(in ev, _screen.Get<PageScreenComponent>().Typed);
    }

    public override void Update(float deltaTime)
    {
        var player = _clicks.LocalPlayer();
        bool can = !_network.IsConnected && player.IsAlive() && ActRules.CanAct(player);
        if (InputActions.IsPressed(GameAction.UseDevice)) Show(IsOpen || !can ? Entity.Null : ScreenInHand(player));
        else if (IsOpen && !Input.IsGameplayBlockedByUi && Input.IsKeyPressed(Key.Escape))
        {
            Input.ConsumeKeyPress(Key.Escape); // so nothing else takes it as "back"
            Show(Entity.Null);
        }
        if (!IsOpen) return;
        if (!can || !_screen.IsAlive() || !InHand(player, _screen.Get<MachineIndicatorComponent>().Machine)) Show(Entity.Null);
        else Refresh();
    }

    private static bool InHand(Entity player, Entity device) =>
        player.Has<HandsComponent>() && HandsSystem.All(player).Any(hand => HandsSystem.Held(hand) == device);

    /// <summary>The screen of what is in the active hand, else of what is in another.</summary>
    private Entity ScreenInHand(Entity player)
    {
        if (!player.Has<HandsComponent>()) return Entity.Null;
        var active = HandsSystem.Held(HandsSystem.Active(player));
        Entity found = Entity.Null;
        Core.World.Query(in Screens, (Entity e, ref MachineIndicatorComponent on) =>
        {
            if (on.Machine != Entity.Null && (on.Machine == active || found == Entity.Null && InHand(player, on.Machine))) found = e;
        });
        return found;
    }

    /// <summary>Has the player work the screen of a device, if it has one, without taking the picture out.</summary>
    public void ShowOnGlass(Entity device)
    {
        if (_network.IsConnected) return;
        Entity found = Entity.Null;
        Core.World.Query(in Screens, (Entity e, ref MachineIndicatorComponent on) => { if (on.Machine == device) found = e; });
        Show(found, true);
    }

    /// <summary>Takes the picture out of a screen, or puts it back.</summary>
    public void Show(Entity screen) => Show(screen, false);

    private void Show(Entity screen, bool onGlass)
    {
        _bar?.Close();
        _typing = false;
        _onGlass = onGlass;
        _screen = _view.Worked = screen.IsAlive() ? screen : Entity.Null;
        _view.Lifted = onGlass ? Entity.Null : _screen;
        if (_screen == Entity.Null) return;
        _bar ??= new TypingBar(Proto, _interaction);
        _bar.Open();
        Refresh();
    }

    private void Refresh()
    {
        var screen = _screen.Get<PageScreenComponent>();
        var words = _bar!.Words;
        _bar.Say(screen.Shown.Count == 0 ? words.DarkHint : screen.Typing ? words.TypingHint : _onGlass ? words.GlassHint : string.Format(words.ReadHint, InputActions.Short(GameAction.Interact)));
        // A page that takes letters gets the keyboard at once, so that nobody walks off while writing.
        if (screen.Typing != _typing) _bar.Take(_typing = screen.Typing);
        if (_typing) _bar.Send(screen.Typed);
    }
}
