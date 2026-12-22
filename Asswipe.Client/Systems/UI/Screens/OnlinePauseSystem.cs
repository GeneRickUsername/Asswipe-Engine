using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Networking;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.UI.Screens;

/// <summary>
/// The in-game menu on a server: Escape opens "OnlinePause" (resume, options, disconnect) and closes it again. Nothing
/// stops; as with any screen the pointer is free and the character takes no input while it is up.
/// </summary>
public sealed class OnlinePauseSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private AccountSystem _accounts = default!;
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private SinglePlayerSystem _singlePlayer = default!;

    public const string PauseScreenId = "OnlinePause";

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -40; // after UiScreenSystem, like SinglePlayerSystem

    private readonly Queue<string> _pending = new();
    /// <summary>The menu was opened and the game has not been returned to: the pause screen or one reached from it.</summary>
    private bool _inMenu;

    public override void Update(float deltaTime)
    {
        while (_pending.TryDequeue(out string? action)) Handle(action);
        HandleEscape();

        string screen = _screens.CurrentScreen;
        if (screen == PauseScreenId) _inMenu = true;
        else if (screen.Length == 0 || screen == UiScreenSystem.StartScreen) _inMenu = false;
        if (!_inMenu) return;

        // The server went away under the menu: there is nothing to resume.
        if (!_network.IsConnected && screen == PauseScreenId)
        {
            _inMenu = false;
            UiRequests.ShowScreen(Core.World, _accounts.Error.Length > 0 ? ServerBrowserSystem.ScreenId : UiScreenSystem.StartScreen);
            return;
        }

        // A ghost or a new body takes the mouse when the server hands it over; the menu keeps it.
        if (Input.CursorMode == EngineCursorMode.Raw) Input.SetCursorMode(EngineCursorMode.Normal);
    }

    private void HandleEscape()
    {
        if (!_network.IsConnected || _accounts.Joining || _console.IsOpen || Input.IsKeyboardCapturedByUi || !Input.IsKeyPressedRaw(Key.Escape)) return;
        if (_screens.CurrentScreen.Length == 0) UiRequests.ShowScreen(Core.World, PauseScreenId);
        else if (_screens.CurrentScreen == PauseScreenId) UiRequests.ShowScreen(Core.World, string.Empty);
    }

    private void Handle(string action)
    {
        switch (action)
        {
            case "online:resume":
                UiRequests.ShowScreen(Core.World, string.Empty);
                break;
            case "online:disconnect":
                _inMenu = false;
                _screens.Show(UiScreenSystem.StartScreen); // now, so the drop isn't taken for the server's doing
                _network.Disconnect();
                break;
        }
    }

    /// <summary>Options opened from the menu leads back to it, not to the main menu.</summary>
    [Event]
    public void OnScreenChanged(ref UiScreenChangedEvent ev)
    {
        if (_inMenu && ev.ScreenId == SinglePlayerSystem.OptionsScreenId)
            _singlePlayer.PointOptionsBack(ev.Root, PauseScreenId);
    }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("online:", StringComparison.Ordinal)) _pending.Enqueue(ev.Action);
    }
}
