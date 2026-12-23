using System.Diagnostics;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Networking;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.UI.Screens;

/// <summary>
/// Drives the "ServerBrowser" screen: LAN discovery through <see cref="ClientNetworkManager"/>, direct queries,
/// a pooled list of <c>ServerRow</c> widgets (one <see cref="ListRowComponent"/> per row, Key = address),
/// selection, and joining with the username and password in the login panel (<see cref="AccountSystem"/>). All view state lives on the screen's widgets; this system only keeps handles
/// to them, which are dropped the moment the screen root dies.
/// </summary>
public sealed class ServerBrowserSystem : EntitySystem
{
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private AccountSystem _accounts = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    public const string ScreenId = "ServerBrowser";
    private const int MaxVisibleRows = 8;
    private const double DoubleClickSeconds = 0.4;
    private const int ErrorLineLength = 34; // characters that fit the login panel's width

    private static readonly Vector4 RowNormal = new(0.11f, 0.11f, 0.12f, 1f);
    private static readonly Vector4 RowHovered = new(0.17f, 0.17f, 0.19f, 1f);
    private static readonly Vector4 RowSelected = new(0.16f, 0.30f, 0.20f, 1f);
    private static readonly Vector4 RowSelectedHovered = new(0.20f, 0.36f, 0.24f, 1f);

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -40; // after UiScreenSystem has applied navigation

    private Entity _root = Entity.Null;
    private Entity _list = Entity.Null;
    private Entity _status = Entity.Null;
    private Entity _empty = Entity.Null;
    private Entity _address = Entity.Null;
    private Entity _connect = Entity.Null;
    private Entity _username = Entity.Null;
    private Entity _password = Entity.Null;
    private Entity _loginError = Entity.Null;
    private readonly List<Entity> _rows = new();

    private int _shownRevision = -1;
    private string _selected = string.Empty;
    private readonly Stopwatch _lastRowClick = Stopwatch.StartNew();

    // Clicks/submits are queued and applied in Update, never inside the interaction system's dispatch.
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();

    public override void Update(float deltaTime)
    {
        if (_screens.CurrentScreen != ScreenId || !_screens.CurrentRoot.IsAlive())
        {
            if (_root != Entity.Null) Detach();
            _pending.Clear();
            return;
        }

        if (_root != _screens.CurrentRoot)
            Attach(_screens.CurrentRoot);

        while (_pending.Count > 0)
        {
            var (action, widget, text) = _pending.Dequeue();
            Handle(action, widget, text);
        }

        if (_network.Revision != _shownRevision)
            Refresh();

        UpdateConnectButton();
        SetText(_loginError, Wrap(_accounts.Error, ErrorLineLength));

        if (Input.IsKeyPressedRaw(Key.Tab))
        {
            if (_interaction.FocusedWidget == _username) _interaction.Focus(_password);
            else if (_interaction.FocusedWidget == _password) _interaction.Focus(_username);
        }
    }

    private void Attach(Entity root)
    {
        _root = root;
        _list = Proto.FindWidget(root, "ServerList");
        _status = Proto.FindWidget(root, "StatusLabel");
        _empty = Proto.FindWidget(root, "EmptyLabel");
        _address = Proto.FindWidget(root, "AddressInput");
        _connect = Proto.FindWidget(root, "ConnectButton");
        _username = Proto.FindWidget(root, "UsernameInput");
        _password = Proto.FindWidget(root, "PasswordInput");
        _loginError = Proto.FindWidget(root, "LoginError");
        SetText(_username, _accounts.Username);
        SetText(_password, _accounts.Password);
        _rows.Clear();
        _selected = string.Empty;
        _shownRevision = -1;

        _network.DiscoverLan();
    }

    private void Detach()
    {
        // The widgets were despawned with the screen; just forget the handles.
        _root = _list = _status = _empty = _address = _connect = _username = _password = _loginError = Entity.Null;
        _rows.Clear();
        _shownRevision = -1;
    }

    private void Handle(string action, Entity widget, string text)
    {
        switch (action)
        {
            case "server:refresh":
                _selected = string.Empty;
                _network.DiscoverLan();
                break;

            case "server:select":
                if (!widget.IsAlive() || !widget.Has<ListRowComponent>()) break;
                string key = widget.Get<ListRowComponent>().Key;
                bool doubleClick = key == _selected && _lastRowClick.Elapsed.TotalSeconds < DoubleClickSeconds;
                _selected = key;
                _lastRowClick.Restart();
                _shownRevision = -1; // redraw selection
                if (doubleClick) Join(key);
                break;

            case "server:query":
            case "server:address":
                string address = action == "server:address" ? text : GetText(_address);
                if (!string.IsNullOrWhiteSpace(address))
                    _network.Query(address.Trim());
                break;

            case "server:connect":
                string target = _selected.Length > 0 ? _selected : GetText(_address).Trim();
                if (target.Length > 0) Join(target);
                break;
        }
    }

    private void Join(string address)
    {
        if (!_accounts.Joining) _accounts.Join(address, GetText(_username).Trim(), GetText(_password));
    }

    /// <summary>Breaks lines between words; labels don't wrap by themselves.</summary>
    private static string Wrap(string text, int length)
    {
        var lines = new List<string> { string.Empty };
        foreach (string word in text.Split(' '))
        {
            if (lines[^1].Length > 0 && lines[^1].Length + 1 + word.Length > length) lines.Add(word);
            else lines[^1] += (lines[^1].Length > 0 ? " " : "") + word;
        }
        return string.Join('\n', lines);
    }

    private void Refresh()
    {
        _shownRevision = _network.Revision;
        var servers = _network.Servers;

        SetText(_status, _network.Status);

        if (_selected.Length > 0 && servers.All(s => s.Address != _selected))
            _selected = string.Empty;

        int shown = Math.Min(servers.Count, MaxVisibleRows);

        // Grow the pool on demand; rows are reused and only hidden when not needed.
        while (_rows.Count < shown && _list.IsAlive())
        {
            Entity row = Proto.SpawnWidget("ServerRow", parent: _list);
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

            var server = servers[i];
            ref var listRow = ref row.Get<ListRowComponent>();
            listRow.Index = i;
            listRow.Key = server.Address;
            listRow.Selected = server.Address == _selected;

            ref var colors = ref row.Get<WidgetStateColorsComponent>();
            colors.Normal = listRow.Selected ? RowSelected : RowNormal;
            colors.Hovered = listRow.Selected ? RowSelectedHovered : RowHovered;

            SetText(Proto.FindWidget(row, "NameCell"), server.Name);
            SetText(Proto.FindWidget(row, "AddressCell"), server.Address);
            SetText(Proto.FindWidget(row, "PlayersCell"), server.PlayerCount.ToString());
            SetText(Proto.FindWidget(row, "PingCell"), $"{server.PingMs} ms");
        }

        string empty = servers.Count == 0
            ? "No servers found. Start Asswipe.Server on the LAN, or type an address below."
            : servers.Count > MaxVisibleRows ? $"+{servers.Count - MaxVisibleRows} more not shown" : string.Empty;
        SetText(_empty, empty); // stays visible (empty) so the panel doesn't change height
    }

    private void UpdateConnectButton()
    {
        if (!_connect.IsAlive()) return;

        string label = _network.IsConnecting ? "Connecting..."
            : _accounts.Joining ? "Logging in..."
            : _selected.Length > 0 ? $"Join {_selected}"
            : "Join address";

        SetText(_connect, label);

        bool canConnect = !_accounts.Joining && (_selected.Length > 0 || GetText(_address).Trim().Length > 0);
        _connect.Get<WidgetInteractableComponent>().Enabled = canConnect;
    }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("server:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith("server:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    private static string GetText(Entity widget) =>
        widget.IsAlive() && widget.Has<WidgetTextComponent>() ? widget.Get<WidgetTextComponent>().Text ?? string.Empty : string.Empty;

    private static void SetText(Entity widget, string text)
    {
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>())
            widget.Get<WidgetTextComponent>().Text = text;
    }
}
