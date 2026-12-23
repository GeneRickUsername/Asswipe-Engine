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
using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// A close look at the screen of a device in hand (<see cref="GameAction.UseDevice"/>, I). A row clicked here is a touch on
/// that screen, and what is typed goes to it, so everything still runs over the device's own wires. Offline only, like boards.
/// </summary>
public sealed class DevicePanelSystem : EntitySystem
{
    [Dependency] private AltClickSystem _clicks = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -79; // after the widgets know what the mouse is on, before anything else takes Escape

    private const string Panel = "DevicePanel", Row = "DevicePanelRow", Close = "device:close", Press = "device:press";
    private const int Backspace = 8, Enter = 13;

    private static readonly QueryDescription Screens = new QueryDescription().WithAll<PageScreenComponent, MachineIndicatorComponent>();
    private readonly List<Entity> _rows = new();
    private Entity _root = Entity.Null, _list, _field, _hint, _screen = Entity.Null;
    private bool _typing;

    public bool IsOpen => _root.IsAlive();

    [Event]
    public void OnClick(ref WidgetClickedEvent ev)
    {
        if (ev.Action == Close) Show(Entity.Null);
        else if (ev.Action == Press && _screen.IsAlive()) _screen.Get<PageScreenComponent>().Press(_rows.IndexOf(ev.Widget));
    }

    [Event]
    public void OnEnter(ref WidgetTextSubmittedEvent ev)
    {
        if (IsOpen && ev.Widget == _field && _screen.IsAlive()) _screen.Get<PageScreenComponent>().Typed.Send(Enter);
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

    /// <summary>Opens the panel on a screen, or closes it.</summary>
    public void Show(Entity screen)
    {
        if (IsOpen)
        {
            if (_interaction.FocusedWidget == _field) _interaction.Focus(Entity.Null);
            Proto.DespawnWidget(_root);
        }
        _rows.Clear();
        (_root, _screen, _typing) = (Entity.Null, screen, false);
        if (screen == Entity.Null || !screen.IsAlive()) return;
        _root = Proto.SpawnWidget(Panel, layer: 6);
        _list = Proto.FindWidget(_root, "List");
        _field = Proto.FindWidget(_root, "Typing");
        _hint = Proto.FindWidget(_root, "Hint");
        Refresh();
    }

    private void Refresh()
    {
        var screen = _screen.Get<PageScreenComponent>();
        var look = _root.Get<DevicePanelComponent>();
        while (_rows.Count < screen.Rows) _rows.Add(Proto.SpawnWidget(Row, parent: _list));
        for (int i = 0; i < _rows.Count; i++)
        {
            var row = i < screen.Shown.Count ? screen.Shown[i] : new ScreenRow("", 0);
            ref var text = ref _rows[i].Get<WidgetTextComponent>();
            text.Text = row.Text;
            text.Color = row.Button == 0 ? look.TextColor : _rows[i].Get<WidgetInteractableComponent>().IsHovered ? look.PointedColor : look.ButtonColor;
        }
        _hint.Get<WidgetTextComponent>().Text = screen.Shown.Count == 0 ? look.DarkHint
            : string.Format(screen.Typing ? look.TypingHint : look.Hint, InputActions.Short(GameAction.Interact));

        if (screen.Typing != _typing)
        {
            // A page that takes letters gets the keyboard at once, so that nobody walks off while writing.
            _typing = screen.Typing;
            _field.Get<WidgetComponent>().Visible = _typing;
            _interaction.Focus(_typing ? _field : Entity.Null);
        }
        if (!_typing || _interaction.FocusedWidget != _field) return;
        ref var typed = ref _field.Get<WidgetTextComponent>();
        if (typed.Text.Length == 0 && Input.IsKeyRepeatingRaw(Key.Backspace)) screen.Typed.Send(Backspace);
        foreach (char letter in typed.Text) screen.Typed.Send(letter);
        typed.Text = "";
    }
}
