using System.Diagnostics;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Movement;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Maps;
using Silk.NET.Input;
using Asswipe.Shared.Components.Player;

namespace Asswipe.Client.Systems.UI.Screens;

/// <summary>
/// Single Player: the "SinglePlayer" screen lists the maps in <c>Assets/Maps</c> (the folder is created when missing;
/// unreadable files show their error), and Play loads the selected one locally with this client as the authority:
/// <see cref="MapSystem"/> instantiates the map and its enemies, the player
/// character is spawned at a player spawn under keyboard control and the combat camera takes over.
///
/// <para>Escape in game opens "SinglePlayerPause" (resume, restart, options, back to the main menu, which unloads the map).
/// Console: <c>maps</c> lists the folder, <c>map &lt;id&gt;</c> plays a map, <c>map unload</c> leaves.</para>
/// </summary>
public sealed class SinglePlayerSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private CombatCameraSystem _combatCamera = default!;
    [Dependency] private AimCameraSystem _aimCamera = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private DevConsoleSystem _console = default!;

    public const string ScreenId = "SinglePlayer";
    public const string PauseScreenId = "SinglePlayerPause";
    public const string OptionsScreenId = "OptionsMenu";
    private const int MaxVisibleRows = 9;
    private const double DoubleClickSeconds = 0.4;

    private static readonly Vector4 RowNormal = new(0.11f, 0.11f, 0.12f, 1f);
    private static readonly Vector4 RowHovered = new(0.17f, 0.17f, 0.19f, 1f);
    private static readonly Vector4 RowSelected = new(0.16f, 0.30f, 0.20f, 1f);
    private static readonly Vector4 RowSelectedHovered = new(0.20f, 0.36f, 0.24f, 1f);
    private static readonly Vector4 RowBroken = new(0.25f, 0.10f, 0.10f, 1f);

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -40;

    private Entity _root = Entity.Null, _list = Entity.Null, _status = Entity.Null, _empty = Entity.Null, _play = Entity.Null, _details = Entity.Null;
    private readonly List<Entity> _rows = new();
    private List<MapFiles.Entry> _entries = new();
    private string _selected = string.Empty;
    private int _scroll;
    private bool _dirty = true;
    private readonly Stopwatch _lastRowClick = Stopwatch.StartNew();
    private readonly Queue<(string Action, Entity Widget)> _pending = new();

    /// <summary>Map id of the running single-player session, empty when none.</summary>
    public string ActiveMap { get; private set; } = string.Empty;
    public Entity PlayerEntity { get; private set; } = Entity.Null;
    public string LastError { get; private set; } = string.Empty;
    public IReadOnlyList<MapFiles.Entry> Entries => _entries;

    public override void RegisterSystem()
    {
        _console.Commands.Register("maps", "maps", "List the map files in Assets/Maps.", ctx =>
        {
            var list = MapFiles.List();
            if (list.Count == 0) ctx.Print($"No maps in {MapFiles.EnsureDirectory()}.");
            foreach (var m in list)
                if (m.Valid) ctx.Print($"{m.Id,-20} {m.Name} (format {m.Format}, {m.Objects} objects, {m.PlayerSpawns} player spawns)");
                else ctx.Error($"{m.Id,-20} {m.Error}");
        });
        _console.Commands.Register("map", "map <id>|unload|status", "Play a map from Assets/Maps in single player, leave it, or show the session.", ctx =>
        {
            string arg = ctx.Args.Length > 0 ? ctx.Args[0] : "status";
            if (arg == "unload") { Leave(); ctx.Success("Left single player."); return; }
            if (arg == "status") { ctx.Print(ActiveMap.Length > 0 ? $"Playing '{ActiveMap}', player #{PlayerEntity.Id}." : "No single-player map loaded."); return; }
            if (MapFiles.ResolvePlayable(arg) == null && CraftFiles.Resolve(arg) != null)
            {
                ctx.Error($"'{arg}' is a craft/station blueprint (Assets/Crafts), not a playable world map. Spawn it from F7 -> Crafts or edit it in Factory Floor.");
                return;
            }
            if (Play(arg)) ctx.Success($"Playing '{arg}'.");
            else ctx.Error(LastError);
        });
    }

    public override void Update(float deltaTime)
    {
        HandleEscape();

        if (_screens.CurrentScreen != ScreenId || !_screens.CurrentRoot.IsAlive())
        {
            if (_root != Entity.Null) Detach();
            DrainPending(onlyGlobal: true);
            return;
        }

        if (_root != _screens.CurrentRoot) Attach(_screens.CurrentRoot);
        HandleScroll();
        DrainPending(onlyGlobal: false);
        if (_dirty) Refresh();
    }

    private void HandleScroll()
    {
        int maxScroll = Math.Max(0, _entries.Count - MaxVisibleRows);
        if (maxScroll == 0) { _scroll = 0; return; }

        int next = _scroll;
        float wheel = Input.ScrollDelta.Y;
        if (wheel != 0f && _list.IsAlive() && _list.Has<WidgetRectComponent>() && _list.Get<WidgetRectComponent>().Contains(Input.MousePosition))
            next -= (int)MathF.Round(wheel);
        if (Input.IsKeyPressedRaw(Key.Up)) next--;
        if (Input.IsKeyPressedRaw(Key.Down)) next++;
        if (Input.IsKeyPressedRaw(Key.PageUp)) next -= MaxVisibleRows;
        if (Input.IsKeyPressedRaw(Key.PageDown)) next += MaxVisibleRows;

        next = Math.Clamp(next, 0, maxScroll);
        if (next != _scroll)
        {
            _scroll = next;
            _dirty = true;
        }
    }

    private void DrainPending(bool onlyGlobal)
    {
        int n = _pending.Count;
        for (int i = 0; i < n; i++)
        {
            var (action, widget) = _pending.Dequeue();
            bool global = action is "sp:resume" or "sp:restart" or "sp:quit";
            if (onlyGlobal && !global) continue;
            Handle(action, widget);
        }
    }

    /// <summary>
    /// Options opened from the pause menu: its Back button and Escape lead back to the pause menu (the prototype's go to
    /// the main menu, which would leave the map running behind it).
    /// </summary>
    [Event]
    public void OnScreenChanged(ref UiScreenChangedEvent ev)
    {
        if (ActiveMap.Length > 0 && ev.ScreenId == OptionsScreenId) PointOptionsBack(ev.Root, PauseScreenId);
    }

    /// <summary>Points the Options screen's Back button and Escape at <paramref name="screenId"/>.</summary>
    internal void PointOptionsBack(Entity root, string screenId)
    {
        if (!root.IsAlive()) return;
        if (root.Has<UiScreenComponent>())
        {
            var screen = root.Get<UiScreenComponent>();
            screen.Back = screenId;
            root.Set(screen);
        }
        var back = Proto.FindWidget(root, "OptionsBackButton");
        if (back != Entity.Null && back.Has<WidgetClickActionComponent>())
            back.Set(new WidgetClickActionComponent { Action = "screen:" + screenId });
    }

    private void HandleEscape()
    {
        if (ActiveMap.Length == 0 || _console.IsOpen || Input.IsKeyboardCapturedByUi || !Input.IsKeyPressedRaw(Key.Escape)) return;
        if (_screens.CurrentScreen.Length == 0) UiRequests.ShowScreen(Core.World, PauseScreenId);
        else if (_screens.CurrentScreen == PauseScreenId) UiRequests.ShowScreen(Core.World, string.Empty);
    }

    // =========================================================================================================
    // Screen
    // =========================================================================================================

    private void Attach(Entity root)
    {
        _root = root;
        _list = Proto.FindWidget(root, "MapList");
        _status = Proto.FindWidget(root, "StatusLabel");
        _empty = Proto.FindWidget(root, "EmptyLabel");
        _details = Proto.FindWidget(root, "DetailsLabel");
        _play = Proto.FindWidget(root, "PlayButton");
        _rows.Clear();
        Rescan();
    }

    private void Detach()
    {
        _root = _list = _status = _empty = _play = _details = Entity.Null;
        _rows.Clear();
    }

    public void Rescan()
    {
        _entries = MapFiles.List();
        if (_selected.Length > 0 && _entries.All(e => e.Id != _selected)) _selected = string.Empty;
        if (_selected.Length == 0) _selected = _entries.FirstOrDefault(e => e.Valid)?.Id ?? string.Empty;
        _dirty = true;
    }

    private void Handle(string action, Entity widget)
    {
        switch (action)
        {
            case "sp:refresh":
                Rescan();
                break;
            case "sp:select":
                if (!widget.IsAlive() || !widget.Has<ListRowComponent>()) break;
                string key = widget.Get<ListRowComponent>().Key;
                bool doubleClick = key == _selected && _lastRowClick.Elapsed.TotalSeconds < DoubleClickSeconds;
                _selected = key;
                _lastRowClick.Restart();
                _dirty = true;
                if (doubleClick) Play(key);
                break;
            case "sp:play":
                if (_selected.Length > 0) Play(_selected);
                break;
            case "sp:resume":
                UiRequests.ShowScreen(Core.World, string.Empty);
                break;
            case "sp:restart":
                if (ActiveMap.Length > 0) Play(ActiveMap);
                break;
            case "sp:quit":
                Leave();
                UiRequests.ShowScreen(Core.World, UiScreenSystem.StartScreen);
                break;
        }
    }

    private void Refresh()
    {
        _dirty = false;
        SetText(_status, $"Maps in {MapFiles.EnsureDirectory()}");

        int maxScroll = Math.Max(0, _entries.Count - MaxVisibleRows);
        _scroll = Math.Clamp(_scroll, 0, maxScroll);
        int shown = Math.Min(_entries.Count - _scroll, MaxVisibleRows);
        while (_rows.Count < shown && _list.IsAlive())
        {
            Entity row = Proto.SpawnWidget("MapRow", parent: _list);
            if (row == Entity.Null) break;
            _rows.Add(row);
        }

        for (int i = 0; i < _rows.Count; i++)
        {
            Entity row = _rows[i];
            if (!row.IsAlive()) continue;
            bool used = i < shown;
            row.Get<WidgetComponent>().Visible = used;
            if (!used) continue;

            int entryIdx = _scroll + i;
            var entry = _entries[entryIdx];
            ref var listRow = ref row.Get<ListRowComponent>();
            listRow.Index = entryIdx;
            listRow.Key = entry.Id;
            listRow.Selected = entry.Id == _selected;
            ref var colors = ref row.Get<WidgetStateColorsComponent>();
            colors.Normal = !entry.Valid ? RowBroken : listRow.Selected ? RowSelected : RowNormal;
            colors.Hovered = listRow.Selected ? RowSelectedHovered : RowHovered;

            SetText(Proto.FindWidget(row, "NameCell"), entry.Valid ? entry.Name : entry.Id);
            SetText(Proto.FindWidget(row, "FileCell"), entry.FileName);
            SetText(Proto.FindWidget(row, "InfoCell"), entry.Valid ? $"v{entry.Format}  {entry.Objects} obj" : "unreadable");
        }

        SetText(_empty, _entries.Count == 0 ? "No maps yet: make one in Editor Selector > Map Editor, or drop a .yml into the folder above."
            : _entries.Count > MaxVisibleRows ? $"Showing {_scroll + 1}-{_scroll + shown} of {_entries.Count} maps (scroll wheel or Up/Down)" : string.Empty);

        var sel = _entries.FirstOrDefault(e => e.Id == _selected);
        SetText(_details, sel == null ? (LastError.Length > 0 ? LastError : "Select a map.")
            : !sel.Valid ? sel.Error
            : $"{sel.Name}: {sel.Objects} objects, {sel.PlayerSpawns} player spawn(s){(sel.PlayerSpawns == 0 ? " (you start at the origin)" : string.Empty)}.");

        if (_play.IsAlive())
        {
            _play.Get<WidgetInteractableComponent>().Enabled = sel != null && sel.Valid;
            SetText(_play, sel != null && sel.Valid ? $"Play {sel.Name}" : "Play");
        }
    }

    // =========================================================================================================
    // Session
    // =========================================================================================================

    /// <summary>Loads <paramref name="mapId"/> as a local single-player game and spawns the player into it.</summary>
    public bool Play(string mapId)
    {
        LastError = string.Empty;
        _aimCamera.Disable();
        if (_network.IsConnected || _network.IsConnecting) _network.Disconnect();

        if (!_maps.Load(mapId, mapInit: true, out string error))
        {
            LastError = error;
            LogError(error);
            _dirty = true;
            ActiveMap = string.Empty;
            return false;
        }

        var site = _maps.FindSpawn(SpawnKind.Player);
        string proto = site.Prototype.Length > 0 ? site.Prototype : MapSystem.DefaultPlayerPrototype;
        PlayerEntity = _maps.SpawnCharacter(proto, site.Position, site.YawDegrees, playerControlled: true);
        if (PlayerEntity == Entity.Null)
        {
            LastError = $"Could not spawn the player prototype '{proto}'.";
            _maps.Unload();
            ActiveMap = string.Empty;
            _dirty = true;
            return false;
        }

        // Rigged characters get the over-the-shoulder aim camera (pole + independent mouse look); others the side view.
        if (PlayerEntity.Has<CharacterRigComponent>()) _aimCamera.Enable();
        else if (!_combatCamera.IsActive && !_combatCamera.Activate(out error)) LogWarning(error);
        ActiveMap = _maps.CurrentMapId;
        UiRequests.ShowScreen(Core.World, string.Empty);
        LogInfo($"Single player: '{ActiveMap}', player #{PlayerEntity.Id} ({proto}) at {site.Position}.");
        return true;
    }

    /// <summary>Puts a new player body at the loaded map's player spawn and gives it the camera (the respawn command).</summary>
    public bool SpawnBody(out string error)
    {
        error = string.Empty;
        var site = _maps.FindSpawn(SpawnKind.Player);
        string proto = site.Prototype.Length > 0 ? site.Prototype : MapSystem.DefaultPlayerPrototype;
        var body = _maps.SpawnCharacter(proto, site.Position, site.YawDegrees, playerControlled: true);
        if (body == Entity.Null) { error = $"Could not spawn the player prototype '{proto}'."; return false; }
        PlayerEntity = body;
        if (body.Has<CharacterRigComponent>()) _aimCamera.Enable();
        else if (!_combatCamera.IsActive && !_combatCamera.Activate(out error)) return false;
        return true;
    }

    /// <summary>Unloads the single-player map and hands the camera back.</summary>
    public void Leave()
    {
        if (ActiveMap.Length == 0) return;
        _aimCamera.Disable();
        _maps.Unload();
        _combatCamera.Deactivate();
        ActiveMap = string.Empty;
        PlayerEntity = Entity.Null;
    }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("sp:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget));
    }

    private static void SetText(Entity widget, string text)
    {
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>())
            widget.Get<WidgetTextComponent>().Text = text;
    }
}
