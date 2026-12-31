using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Admin;
using Asswipe.Client.Systems.Spawning;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Maps;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.UI;

public enum SpawnTab : byte { Things, Parts, Crafts, Levels }

/// <summary>
/// The spawn menu (F7 or <c>spawnmenu</c>), the same one in the running game and in the Map Editor: things, parts of maps, and
/// levels to stamp (<see cref="SpawnLevelsSystem"/>). Picking a thing or a part closes the menu; each left click then puts one on
/// the surface under the mouse, until right click or Escape. Where it goes is up to <see cref="Target"/>. Admins only.
/// </summary>
public sealed class SpawnMenuSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private AdminSystem _admin = default!;
    [Dependency] private LiveSpawnSystem _live = default!;
    [Dependency] private SpawnSurfaceSystem _surface = default!;
    [Dependency] private SpawnLevelsSystem _levels = default!;
    [Dependency] private StampOutlineSystem _outline = default!;

    private const string Screen = "SpawnMenu", Body = "SpawnMenuBody";
    private const int Columns = 8, Rows = 5;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -74; // after input has written this frame's intents, before combat reads them

    private readonly List<Entity> _cells = new();
    private Entity _body = Entity.Null, _search, _status, _grid, _page, _levelsPage;
    private string _filter = string.Empty;
    private int _at;
    private string _thing = string.Empty;
    private string _craft = string.Empty;
    private SpawnPartPrototype? _part;

    /// <summary>Where what is picked goes. An editor puts itself here while it is open.</summary>
    public ISpawnTarget Target { get => _target ?? _live; set => _target = value; }
    private ISpawnTarget? _target;

    /// <summary>The screen an editor shows the menu in. In the game the menu is a screen itself.</summary>
    public string? Host { get; private set; }

    public SpawnTab Tab { get; private set; }
    public bool IsOpen => _body.IsAlive();
    /// <summary>Something was picked, and clicks put it down.</summary>
    public bool Placing => _thing.Length > 0 || _craft.Length > 0 || _part != null || _levels.Placing;
    /// <summary>It used the Escape or the right click of this frame.</summary>
    public bool Took { get; private set; }
    /// <summary>Where the next one would go.</summary>
    public SpawnSpot? Spot { get; private set; }
    public string Said { get; private set; } = string.Empty;

    public override void RegisterSystem() =>
        _console.Commands.Register("spawnmenu", "spawnmenu", "Open or close the spawn menu (also F7).", _ => Toggle());

    /// <summary>An editor takes the menu into its own screen, and gets what is picked.</summary>
    public void Enter(string screen, ISpawnTarget target)
    {
        Leave();
        (Host, _target) = (screen, target);
    }

    public void Leave()
    {
        Close();
        Stop();
        (Host, _target) = (null, null);
    }

    public void Toggle()
    {
        if (IsOpen) Close();
        else if (_admin.IsAdmin) Open();
        else LogWarning("The spawn menu is for admins.");
    }

    public void Open(SpawnTab? tab = null)
    {
        if (tab is { } wanted) Tab = wanted;
        if (IsOpen) { Turn(Tab); return; }
        Stop();
        if (Host != null)
        {
            if (_screens.CurrentScreen != Host || !_screens.CurrentRoot.IsAlive()) return;
            _body = Proto.SpawnWidget(Body, parent: _screens.CurrentRoot);
            Input.SetCursorMode(EngineCursorMode.Normal);
        }
        else
        {
            // Never destroy an active menu or non-hosting editor screen (e.g. WeaponEditor, Workbench, EditorSelector).
            if (_screens.CurrentScreen.Length > 0 && _screens.CurrentScreen != Screen)
            {
                LogWarning($"Spawn menu (F7) is only available in gameplay, Map Editor, or Factory Floor (not on '{_screens.CurrentScreen}').");
                return;
            }
            if (!_screens.Show(Screen)) return;
            _body = Proto.FindWidget(_screens.CurrentRoot, "SpawnBody");
            Input.SetCursorMode(EngineCursorMode.Normal);
        }
        Attach();
    }

    public void Close()
    {
        if (Host == null && _screens.CurrentScreen == Screen) _screens.Show(string.Empty);
        else if (_body.IsAlive()) Proto.DespawnWidget(_body);
        _body = Entity.Null;
        _cells.Clear();
        _outline.Hide();
    }

    /// <summary>Stops putting things down.</summary>
    public void Stop()
    {
        (_thing, _craft, _part, Spot) = (string.Empty, string.Empty, null, null);
        _levels.Stop();
        _outline.Hide();
    }

    public void PickThing(string prototype)
    {
        Close();
        (_thing, _craft, _part) = (prototype, string.Empty, null);
        Say($"Placing '{prototype}': left click to put one down, right click or Escape to stop.");
    }

    public void PickCraft(string craftId)
    {
        Close();
        (_thing, _craft, _part) = (string.Empty, craftId, null);
        Say($"Placing craft '{craftId}': left click to spawn it, right click or Escape to stop.");
    }

    public void PickPart(SpawnPartPrototype part)
    {
        Close();
        (_thing, _craft, _part) = (string.Empty, string.Empty, part);
        Say($"Placing a {part.Title.ToLowerInvariant()}: left click to put one down, right click or Escape to stop.");
    }

    private void Say(string text)
    {
        Said = text;
        if (text.Length > 0) LogInfo(text);
    }

    private void Attach()
    {
        _search = Proto.FindWidget(_body, "SpawnSearch");
        _status = Proto.FindWidget(_body, "SpawnStatus");
        _grid = Proto.FindWidget(_body, "SpawnGrid");
        _page = Proto.FindWidget(_body, "SpawnGridPage");
        _levelsPage = Proto.FindWidget(_body, "SpawnLevelsPage");
        _cells.Clear();
        for (int i = 0; i < Columns * Rows; i++)
        {
            var cell = Proto.SpawnWidget("SpawnCell", parent: _grid);
            cell.Get<WidgetRectComponent>().Position = new Vector2(100 * (i % Columns), 100 * (i / Columns));
            _cells.Add(cell);
        }
        _levels.Attach(_levelsPage);
        Turn(Tab);
    }

    private void Turn(SpawnTab tab)
    {
        (Tab, _at) = (tab, 0);
        if (!IsOpen) return;
        _page.Get<WidgetComponent>().Visible = tab != SpawnTab.Levels;
        _levelsPage.Get<WidgetComponent>().Visible = tab == SpawnTab.Levels;
        if (tab != SpawnTab.Levels) _outline.Hide();
        foreach (var (name, of) in new[] { ("TabThings", SpawnTab.Things), ("TabParts", SpawnTab.Parts), ("TabCrafts", SpawnTab.Crafts), ("TabLevels", SpawnTab.Levels) })
            if (Proto.FindWidget(_body, name) is var button && button.IsAlive() && button.Has<WidgetTextComponent>())
                button.Get<WidgetTextComponent>().Color = of == tab ? new Vector4(1f, 0.78f, 0.25f, 1f) : new Vector4(0.8f, 0.8f, 0.84f, 1f);
    }

    [Event]
    public void OnClick(ref WidgetClickedEvent ev)
    {
        switch (ev.Action)
        {
            case "spawn:close": Close(); break;
            case "spawn:prev": _at--; break;
            case "spawn:next": _at++; break;
            case "spawn:tab-things": Turn(SpawnTab.Things); break;
            case "spawn:tab-parts": Turn(SpawnTab.Parts); break;
            case "spawn:tab-crafts": Turn(SpawnTab.Crafts); break;
            case "spawn:tab-levels": Turn(SpawnTab.Levels); break;
            case "spawn:cell":
                int i = _cells.IndexOf(ev.Widget);
                if (i < 0 || !ev.Widget.Has<WidgetImageComponent>()) return;
                string id = ev.Widget.Get<WidgetImageComponent>().Icon;
                if (Tab == SpawnTab.Things && id.Length > 0) PickThing(id);
                else if (Tab == SpawnTab.Crafts && Crafts().ElementAtOrDefault(_at * _cells.Count + i) is { Length: > 0 } craftId) PickCraft(craftId);
                else if (Tab == SpawnTab.Parts && Parts().ElementAtOrDefault(_at * _cells.Count + i) is { } part) PickPart(part);
                break;
        }
    }

    private List<SpawnPartPrototype> Parts() => Proto.EnumeratePrototypes<SpawnPartPrototype>()
        .Where(p => p.Title.Contains(_filter, StringComparison.OrdinalIgnoreCase)).OrderBy(p => p.Place).ToList();

    /// <summary>Craft / vehicle blueprint maps saved in Assets/Crafts (separate from playable world maps).</summary>
    private List<string> Crafts() => CraftFiles.List()
        .Where(c => c.Valid && c.Id.Contains(_filter, StringComparison.OrdinalIgnoreCase))
        .Select(c => c.Id)
        .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>What can be spawned as it is. Parts of maps have a tab of their own.</summary>
    private List<string> Things() => Proto.EntityPrototypeIds.Where(id => id.Contains(_filter, StringComparison.OrdinalIgnoreCase) && !MapOnly(id)).Order().ToList();

    public bool MapOnly(string id) => Proto.TryGetEntityPrototype(id) is { } p && p.Components.Keys.Any(k => MapOnlyComponents.Contains(k));

    private static readonly HashSet<string> MapOnlyComponents = new(StringComparer.OrdinalIgnoreCase) { "MapInfo", "MapBrush", "LaneTrack", "FreeRoamZone", "SpawnPoint", "LevelStamp", "SolarBody" };

    public override void Update(float deltaTime)
    {
        Took = false;
        if (_live.Answer is { } answer) { Say(answer); _levels.Say(answer); _live.Answer = null; }
        if (Input.IsKeyPressedRaw(Key.F7) && !Input.IsKeyboardCapturedByUi) Toggle();
        if (_body != Entity.Null && !_body.IsAlive()) Close(); // its screen went away
        if (IsOpen)
        {
            if (Input.IsKeyPressedRaw(Key.Escape) && !Input.IsKeyboardCapturedByUi)
            {
                Input.ConsumeKeyPress(Key.Escape);
                Took = true;
                Close();
            }
            else if (Tab == SpawnTab.Levels)
            {
                _levels.Refresh(Target);
                if (_levels.Placing) Close();
            }
            else Refresh();
        }
        else if (Placing) Place();
    }

    private void Refresh()
    {
        string filter = _search.IsAlive() ? _search.Get<WidgetTextComponent>().Text ?? string.Empty : string.Empty;
        if (filter != _filter) (_filter, _at) = (filter, 0);
        var shown = Tab switch
        {
            SpawnTab.Parts => Parts().Select(p => (Icon: p.Entity, p.Title)).ToList(),
            SpawnTab.Crafts => Crafts().Select(id => (Icon: string.Empty, Title: id)).ToList(),
            _ => Things().Select(id => (Icon: id, Title: id)).ToList()
        };
        int pages = Math.Max(1, (shown.Count + _cells.Count - 1) / _cells.Count);
        _at = Math.Clamp(_at, 0, pages - 1);
        for (int i = 0; i < _cells.Count; i++)
        {
            int at = _at * _cells.Count + i;
            var (icon, title) = at < shown.Count ? shown[at] : (string.Empty, string.Empty);
            _cells[i].Get<WidgetComponent>().Visible = title.Length > 0;
            _cells[i].Get<WidgetImageComponent>().Icon = icon;
            _cells[i].Get<WidgetTextComponent>().Text = title.Length > 13 ? title[..12] + "." : title;
        }
        string tabNoun = Tab switch { SpawnTab.Parts => "parts", SpawnTab.Crafts => "crafts", _ => "things" };
        if (_status.IsAlive()) _status.Get<WidgetTextComponent>().Text = $"{shown.Count} {tabNoun}, page {_at + 1} of {pages}";
    }

    private void Place()
    {
        // The click that places must not also swing.
        if (_live.Player is var player && player != Entity.Null && player.Has<CombatActionComponent>())
        {
            ref var intent = ref player.Get<CombatActionComponent>().Intent;
            intent.Attack = false; intent.AttackHeld = false; intent.Heavy = false; intent.Throw = false; intent.Block = false;
        }
        if (Input.IsKeyPressedRaw(Key.Escape) && !Input.IsKeyboardCapturedByUi || Input.IsMouseButtonPressed(MouseButton.Right) && !Input.IsMouseCapturedByUi)
        {
            if (Input.IsKeyPressedRaw(Key.Escape)) Input.ConsumeKeyPress(Key.Escape);
            Took = true;
            Stop();
            return;
        }
        if (Input.IsMouseCapturedByUi || Host == null && Input.IsGameplayBlockedByUi) return;
        if (!_surface.TryMouse(Target.Floor, out var spot)) { Spot = null; _outline.Hide(); return; }
        Spot = spot;
        bool click = Input.IsMouseButtonPressed(MouseButton.Left);
        if (_levels.Placing)
        {
            _levels.At(spot, click, Target);
            if (!_levels.Placing) Stop();
            return;
        }
        if (_craft.Length > 0)
        {
            var what = new LevelStampComponent { Level = _craft };
            var stands = new TransformComponent { Position = spot.At, Rotation = spot.Turn, Scale = Vector3.One };
            bool fine = _outline.Show(what, stands, out string err);
            if (click)
            {
                if (!fine) { Say(err); return; }
                bool done = Target.Stamp(what, stands, Entity.Null, out string said);
                Say(said);
                if (!done) Stop();
            }
            return;
        }
        _outline.Show(spot);
        if (click) PutHere(spot);
    }

    /// <summary>Puts one of what is picked somewhere.</summary>
    public bool PutHere(in SpawnSpot spot)
    {
        bool done = _part != null ? Target.Put(_part, spot, out string said) : Target.Put(_thing, spot, out said);
        Say(said);
        if (!done) Stop();
        return done;
    }

    /// <summary>Puts one into the running game. It goes when the map does. Null when it can't be made.</summary>
    public Entity Put(string prototype, Vector3D<double> at) => _live.Make(prototype, new SpawnSpot(at, Quaternion.Identity));
}
