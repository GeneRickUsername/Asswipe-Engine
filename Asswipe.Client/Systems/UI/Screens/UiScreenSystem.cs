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
/// Owns the full-screen menu state. The active screen is simply the widget root carrying
/// <see cref="UiScreenComponent"/>; there is at most one. Navigation goes through <see cref="UiRequestComponent"/>
/// entities (see <see cref="UiRequests"/>) so click handlers and console commands never despawn widgets
/// while another system is walking them.
///
/// On every switch the old tree is despawned, hover/press/focus is reset and pending key presses are dropped,
/// so neither stale widgets nor stale input carry over to the next screen.
/// </summary>
public sealed class UiScreenSystem : EntitySystem
{
    [Dependency] private GameWindow _window = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private AccountSystem _accounts = default!;

    public const string StartScreen = "MainMenu";
    public const int ScreenLayer = 10;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -50;

    private static readonly QueryDescription ScreenQuery = new QueryDescription().WithAll<UiScreenComponent, WidgetComponent>();

    private readonly List<UiRequestComponent> _requests = new();
    private readonly List<Entity> _screens = new();
    private bool _started;
    private bool _networkHooked;

    /// <summary>True once the initial startup screen (<see cref="StartScreen"/>) has been requested.</summary>
    public bool HasStarted => _started;

    /// <summary>Id of the visible screen, or empty when in-game.</summary>
    public string CurrentScreen { get; private set; } = string.Empty;

    public Entity CurrentRoot { get; private set; } = Entity.Null;

    public override void Update(float deltaTime)
    {
        if (!_networkHooked)
        {
            _accounts.LoggedIn += OnLoggedIn;
            _network.Disconnected += OnDisconnected;
            _networkHooked = true;
        }

        if (!_started)
        {
            _started = true;
            UiRequests.ShowScreen(Core.World, StartScreen);
        }

        UiRequests.Drain(Core.World, kind => kind is UiRequestKind.ShowScreen or UiRequestKind.Quit, _requests);

        foreach (var request in _requests)
        {
            if (request.Kind == UiRequestKind.Quit)
            {
                _window.RequestClose();
                continue;
            }

            Show(request.Target);
        }

        // Someone may have despawned the screen behind our back (console, editor code...).
        if (CurrentRoot != Entity.Null && !CurrentRoot.IsAlive())
        {
            CurrentRoot = Entity.Null;
            CurrentScreen = string.Empty;
        }

        // Escape walks back up the menu (the text field consumes Escape first when one is focused).
        if (CurrentRoot != Entity.Null && !_console.IsOpen && !Input.IsKeyboardCapturedByUi && Input.IsKeyPressedRaw(Key.Escape))
        {
            string back = CurrentRoot.Get<UiScreenComponent>().Back;
            if (!string.IsNullOrEmpty(back))
                Leave(back);
        }

        // Menus and the console are modal for gameplay keys.
        Input.IsGameplayBlockedByUi = CurrentRoot != Entity.Null && CurrentRoot.Get<UiScreenComponent>().Modal || _console.IsOpen;
    }

    /// <summary>Goes to another screen because the user asked to, unless the current one holds on to unsaved work.</summary>
    public bool Leave(string screenId)
    {
        var ev = new UiScreenLeavingEvent(CurrentScreen, screenId);
        EventBus.Send(ref ev);
        if (ev.Cancelled) return false;
        UiRequests.ShowScreen(Core.World, screenId);
        return true;
    }

    /// <summary>Switches screens immediately. Prefer <see cref="UiRequests.ShowScreen"/> from event handlers.</summary>
    public bool Show(string screenId)
    {
        screenId ??= string.Empty;

        if (screenId.Length > 0 && Proto.TryIndex<Shared.Prototypes.UI.WidgetPrototype>(screenId) == null)
        {
            LogError($"Unknown screen '{screenId}' (no WidgetPrototype with that id).");
            return false;
        }

        // Despawn every screen root, not just the one we know about, so nothing can leak.
        _screens.Clear();
        Core.World.Query(in ScreenQuery, (Entity entity) => _screens.Add(entity));
        foreach (var screen in _screens)
            Proto.DespawnWidget(screen);

        _interaction.ResetState();
        Input.ResetKeyboard();

        CurrentRoot = Entity.Null;
        CurrentScreen = string.Empty;

        if (screenId.Length == 0)
            return true;

        Entity root = Proto.SpawnWidget(screenId, layer: ScreenLayer);
        if (root == Entity.Null)
            return false;

        // The prototype normally declares UiScreen itself (for 'back'); make sure the id is right either way.
        var screenComponent = root.Has<UiScreenComponent>() ? root.Get<UiScreenComponent>() : new UiScreenComponent();
        screenComponent.ScreenId = screenId;
        if (root.Has<UiScreenComponent>()) root.Set(screenComponent);
        else root.Add(screenComponent);

        CurrentRoot = root;
        CurrentScreen = screenId;

        // A menu needs a pointer.
        if (Input.CursorMode == EngineCursorMode.Raw)
            Input.SetCursorMode(EngineCursorMode.Normal);

        var ev = new UiScreenChangedEvent(screenId, root);
        EventBus.Send(ref ev);
        return true;
    }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action == "quit")
            UiRequests.Quit(Core.World);
        else if (ev.Action.StartsWith("screen:", StringComparison.Ordinal))
            Leave(ev.Action["screen:".Length..]);
    }

    // Network callbacks fire from ClientNetworkSystem.PollEvents on the engine thread.
    // Not on connect: a refused login stays on the server browser, which says why.
    private void OnLoggedIn() => UiRequests.ShowScreen(Core.World, string.Empty);

    private void OnDisconnected(LiteNetLib.DisconnectReason reason)
    {
        if (CurrentScreen.Length == 0)
            UiRequests.ShowScreen(Core.World, _accounts.Error.Length > 0 ? ServerBrowserSystem.ScreenId : StartScreen);
    }
}


