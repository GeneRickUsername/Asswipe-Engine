using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Engine;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Admin;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Machines;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Maps;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.UI;

/// <summary>
/// The entity spawn menu (F7 or <c>spawnmenu</c>): every entity prototype with its icon, searchable. Picking one closes
/// the menu; each left click then puts one in the world, until right click or Escape. Admins only: on a server the
/// server does the spawning.
/// </summary>
public sealed class SpawnMenuSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private AdminSystem _admin = default!;
    [Dependency] private MapSystem _maps = default!;

    private const string Screen = "SpawnMenu";
    private const int Columns = 8, Rows = 5;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -74; // after input has written this frame's intents, before combat reads them

    private static readonly QueryDescription Widgets = new QueryDescription().WithAll<WidgetComponent>();
    private static readonly QueryDescription Players = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    private readonly List<Entity> _cells = new();
    private Entity _root = Entity.Null, _search, _status;
    private string _filter = string.Empty, _placing = string.Empty;
    private int _page;

    public override void RegisterSystem() =>
        _console.Commands.Register("spawnmenu", "spawnmenu", "Open or close the entity spawn menu (also F7).", _ => Toggle());

    private void Toggle()
    {
        if (_screens.CurrentScreen == Screen) _screens.Show(string.Empty);
        else if (_admin.IsAdmin) _screens.Show(Screen);
        else LogWarning("The spawn menu is for admins.");
    }

    [Event]
    public void OnClick(ref WidgetClickedEvent ev)
    {
        if (ev.Action == "spawn:close") _screens.Show(string.Empty);
        else if (ev.Action == "spawn:prev") _page--;
        else if (ev.Action == "spawn:next") _page++;
        else if (ev.Action == "spawn:cell")
        {
            int i = _cells.IndexOf(ev.Widget);
            if (i < 0 || !ev.Widget.Has<WidgetImageComponent>()) return;
            _placing = ev.Widget.Get<WidgetImageComponent>().Icon;
            if (_placing.Length == 0) return;
            _screens.Show(string.Empty);
            LogInfo($"Placing '{_placing}': left click to put one down, right click or Escape to stop.");
        }
    }

    public override void Update(float deltaTime)
    {
        if (Input.IsKeyPressedRaw(Key.F7) && !Input.IsKeyboardCapturedByUi) Toggle();
        if (_screens.CurrentScreen == Screen)
        {
            if (Input.IsKeyPressedRaw(Key.Escape) && !Input.IsKeyboardCapturedByUi) _screens.Show(string.Empty);
            else Refresh();
        }
        else if (_placing.Length > 0) Place();
    }

    private Entity Find(string name)
    {
        var found = Entity.Null;
        Core.World.Query(in Widgets, (Entity e) => { if (e.Get<WidgetComponent>().Name == name) found = e; });
        return found;
    }

    private void Refresh()
    {
        if (_root != _screens.CurrentRoot)
        {
            _root = _screens.CurrentRoot;
            _placing = string.Empty;
            _cells.Clear();
            var grid = Find("SpawnGrid");
            _search = Find("SpawnSearch");
            _status = Find("SpawnStatus");
            if (grid == Entity.Null) return;
            for (int i = 0; i < Columns * Rows; i++)
            {
                var cell = Proto.SpawnWidget("SpawnCell", parent: grid);
                cell.Get<WidgetRectComponent>().Position = new Vector2(100 * (i % Columns), 100 * (i / Columns));
                _cells.Add(cell);
            }
        }
        if (_cells.Count == 0) return;

        string filter = _search != Entity.Null && _search.IsAlive() ? _search.Get<WidgetTextComponent>().Text ?? string.Empty : string.Empty;
        if (filter != _filter) (_filter, _page) = (filter, 0);
        var ids = Proto.EntityPrototypeIds.Where(p => p.Contains(_filter, StringComparison.OrdinalIgnoreCase)).Order().ToList();
        int pages = Math.Max(1, (ids.Count + _cells.Count - 1) / _cells.Count);
        _page = Math.Clamp(_page, 0, pages - 1);

        for (int i = 0; i < _cells.Count; i++)
        {
            int at = _page * _cells.Count + i;
            string id = at < ids.Count ? ids[at] : string.Empty;
            _cells[i].Get<WidgetComponent>().Visible = id.Length > 0;
            _cells[i].Get<WidgetImageComponent>().Icon = id;
            _cells[i].Get<WidgetTextComponent>().Text = id.Length > 13 ? id[..12] + "." : id;
        }
        if (_status != Entity.Null && _status.IsAlive())
            _status.Get<WidgetTextComponent>().Text = $"{ids.Count} entities, page {_page + 1} of {pages}";
    }

    private void Place()
    {
        var player = Entity.Null;
        Core.World.Query(in Players, (Entity e) => { if (e.Get<CombatMovementComponent>().PlayerControlled) player = e; });
        // The click that places must not also swing.
        if (player != Entity.Null && player.Has<CombatActionComponent>())
        {
            ref var intent = ref player.Get<CombatActionComponent>().Intent;
            intent.Attack = false; intent.AttackHeld = false; intent.Heavy = false; intent.Throw = false; intent.Block = false;
        }

        if (Input.IsKeyPressedRaw(Key.Escape) || Input.IsMouseButtonPressed(MouseButton.Right)) { _placing = string.Empty; return; }
        if (!Input.IsMouseButtonPressed(MouseButton.Left) || Input.IsMouseCapturedByUi || Input.IsGameplayBlockedByUi) return;
        if (!EditorViewport.TryMouseRay(out var origin, out var direction)) return;

        // Onto the floor the player stands on (else y = 0).
        double floor = player != Entity.Null ? player.Get<TransformComponent>().Position.Y : 0.0;
        double t = Math.Abs(direction.Y) > 1e-4f ? (floor - origin.Y) / direction.Y : -1.0;
        if (t <= 0.0 || t > 200.0) return;
        if (_network.IsConnected)
        {
            if (_network.Connection.ServerPeer is { } peer)
                Core.NetworkMessageManager.SendMessage(peer, new AdminSpawnMessage
                {
                    Prototype = _placing, X = (float)(origin.X + direction.X * t), Y = (float)floor, Z = (float)(origin.Z + direction.Z * t)
                }, DeliveryMethod.ReliableOrdered);
            return;
        }
        if (Put(_placing, new Vector3D<double>(origin.X + direction.X * t, floor, origin.Z + direction.Z * t)) == Entity.Null) _placing = string.Empty;
    }

    /// <summary>Puts one into the world. It goes when the map does. Null when it can't be made.</summary>
    public Entity Put(string prototype, Vector3D<double> at)
    {
        var entity = Core.SpawnFromPrototype(prototype, new Dictionary<Type, Dictionary<string, object>>
        {
            [typeof(TransformComponent)] = new() { ["position"] = new List<object> { at.X, at.Y, at.Z } }
        });
        if (entity == Entity.Null || !entity.IsAlive()) return Entity.Null;
        if (entity.Has<TransformComponent>() && !entity.Has<TransformDirtyComponent>()) entity.Add(new TransformDirtyComponent());
        _maps.Adopt(entity);
        return entity;
    }
}
