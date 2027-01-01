using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.UI;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Spawning;

/// <summary>The Levels tab of the spawn menu: picks a level, says where it goes and how it moves, and lists the stamps there are.</summary>
public sealed class SpawnLevelsSystem : EntitySystem
{
    [Dependency] private LevelStampSystem _stamps = default!;
    [Dependency] private SolarBodySystem _bodies = default!;
    [Dependency] private SpawnSurfaceSystem _surface = default!;
    [Dependency] private StampOutlineSystem _outline = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;
    [Dependency] private MapSystem _maps = default!;

    private const int LevelRows = 16, StampRows = 14;
    private static readonly Vector4 Chosen = new(1f, 0.78f, 0.25f, 1f), Plain = new(0.85f, 0.85f, 0.88f, 1f);
    private static readonly QueryDescription AllStamps = new QueryDescription().WithAll<LevelStampComponent>();

    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();
    private readonly List<Entity> _levelRows = new(), _stampRows = new();
    private PropertyTable? _table;
    private Entity _page = Entity.Null, _props, _note, _stampButton;
    private List<string> _levels = new();
    private List<Entity> _made = new();
    private Entity _chosen = Entity.Null, _moving = Entity.Null;
    private int _row, _levelAt, _stampAt;
    private string _said = string.Empty;

    public StampForm Form { get; } = new();
    /// <summary>The level is chosen, and the next click says where.</summary>
    public bool Placing { get; private set; }

    public void Attach(Entity page)
    {
        (_page, _props, _note, _stampButton) = (page, Proto.FindWidget(page, "StampProps"), Proto.FindWidget(page, "StampNote"), Proto.FindWidget(page, "StampButton"));
        (_table ??= new PropertyTable(Proto, _interaction, "stamp", visibleRows: 12, nameWidth: 100f, valueWidth: 124f)).Detach();
        _pending.Clear();
        Fill(_levelRows, "LevelRows", LevelRows, "stamp:level");
        Fill(_stampRows, "StampRows", StampRows, "stamp:pick");
        _levels = MapFiles.ListStampables().Where(f => f.Valid && !f.Id.Equals(_maps.CurrentMapId, StringComparison.OrdinalIgnoreCase)).Select(f => f.Id).ToList();
        if (!_levels.Contains(Form.What.Level)) Form.What.Level = _levels.FirstOrDefault() ?? string.Empty;
        Form.Build(_bodies.AllBodies().ToList());
        _said = string.Empty;
    }

    private void Fill(List<Entity> rows, string container, int count, string action)
    {
        rows.Clear();
        var into = Proto.FindWidget(_page, container);
        for (int i = 0; i < count; i++)
        {
            var row = Proto.SpawnWidget("SpawnRow", parent: into);
            row.Get<WidgetClickActionComponent>().Action = action;
            rows.Add(row);
        }
    }

    public void Stop() => Placing = false;

    public void Say(string text) => _said = text;

    [Event]
    public void OnClick(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("stamp:", StringComparison.Ordinal)) _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    [Event]
    public void OnTyped(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith("stamp:", StringComparison.Ordinal)) _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    /// <summary>Runs while the tab is shown.</summary>
    public void Refresh(ISpawnTarget target)
    {
        while (_pending.Count > 0 && !Placing)
        {
            var (action, widget, text) = _pending.Dequeue();
            Handle(action, target, widget, text);
        }
        if (Placing || !_page.IsAlive()) return;

        _made = All();
        if (!_made.Contains(_chosen)) _chosen = Entity.Null;
        if (!_made.Contains(_moving)) _moving = Entity.Null;
        _levelAt = Rows(_levelRows, _levels, _levelAt, _levels.IndexOf(Form.What.Level));
        _stampAt = Rows(_stampRows, _made.Select(Describe).ToList(), _stampAt, _made.IndexOf(_chosen));
        _table!.Sync(_props, Form.Rows, _row);
        Text(_stampButton, _moving != Entity.Null ? "Move it" : Form.What.On.Length == 0 && Form.Spot == StampSpot.Mouse ? "Stamp: click where" : "Stamp");
        Text(_note, Note(target));
    }

    /// <summary>The stamps of the map: on a server's client those it knows of.</summary>
    private List<Entity> All()
    {
        var mine = _stamps.All();
        if (mine.Count > 0) return mine;
        Core.World.Query(in AllStamps, (Entity e) => { if (MapSystem.StampOf(e) == 0) mine.Add(e); });
        return mine.OrderBy(e => e.Id).ToList();
    }

    private static string Describe(Entity stamp)
    {
        var what = stamp.Get<LevelStampComponent>();
        string where = what.On.Length > 0 ? $"{(what.Moves ? "round" : "on")} {what.On}" : what.Moves ? "flying" : "locked";
        string state = !stamp.Has<LevelStampStateComponent>() ? "" : stamp.Get<LevelStampStateComponent>() switch { { Refused: true } => " (can't be placed)", { Loaded: false } => " (far)", _ => "" };
        return $"{what.Level}, {where}{state}";
    }

    private static int Rows(List<Entity> rows, List<string> texts, int at, int chosen)
    {
        if (rows.Count == 0) return 0;
        var into = rows[0].Get<WidgetComponent>().Parent;
        if (Input.ScrollDelta.Y != 0f && into.IsAlive() && into.Get<WidgetRectComponent>().Contains(Input.MousePosition)) at -= Math.Sign(Input.ScrollDelta.Y);
        at = Math.Clamp(at, 0, Math.Max(0, texts.Count - rows.Count));
        for (int i = 0; i < rows.Count; i++)
        {
            bool used = at + i < texts.Count;
            rows[i].Get<WidgetComponent>().Visible = used;
            if (!used) continue;
            rows[i].Get<ListRowComponent>().Index = at + i;
            ref var text = ref rows[i].Get<WidgetTextComponent>();
            (text.Text, text.Color) = (texts[at + i], at + i == chosen ? Chosen : Plain);
        }
        return at;
    }

    private static void Text(Entity widget, string text)
    {
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>()) widget.Get<WidgetTextComponent>().Text = text;
    }

    /// <summary>What the form means, and where the path it gives would go.</summary>
    private string Note(ISpawnTarget target)
    {
        string way = string.Empty;
        if (_stamps.TryPath(Form.What, out double low, out double high, out double period))
            way = $"Lowest {StampForm.Metres(low)}, highest {StampForm.Metres(high)}" + (double.IsFinite(period) ? $", round in {period / 60.0:0.#} min. " : ". ");
        else if (!Form.What.Moves) way = "Without a speed it is locked where it is. ";
        if (Form.What.Level.Length == 0) return "There is no level to stamp.";
        if (!TryStands(target, out var stands)) { _outline.Hide(); return way + _said; }
        bool fine = _outline.Show(Form.What, stands, out string error);
        return way + (fine ? _said : error);
    }

    /// <summary>Where the form's stamp stands, when that doesn't take a click.</summary>
    private bool TryStands(ISpawnTarget target, out TransformComponent stands)
    {
        stands = new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One };
        if (Form.What.On.Length > 0) return true;
        if (Form.Spot == StampSpot.Mouse) return false;
        if (!Editor.EditorViewport.TryRay(new Vector2(Input.FramebufferSize.X, Input.FramebufferSize.Y) * 0.5f, out var eye, out var way)) return false;
        var at = eye + way.ToDouble() * Form.Distance;
        var turn = _surface.Upright(at);
        stands.Position = at + Vector3.Transform(Vector3.UnitY, turn).ToDouble() * Form.What.Height;
        stands.Rotation = turn;
        return true;
    }

    /// <summary>Does what a button or row of the tab says (buttons and tests share this).</summary>
    public void Handle(string action, ISpawnTarget target, Entity widget = default, string text = "")
    {
        if (_table != null && _table.Owns(action))
        {
            if (!_table.TryHandle(action, widget, text, Form.Rows, out int row, out bool changed)) return;
            _row = row;
            if (changed) { Form.Build(_bodies.AllBodies().ToList()); _row = Math.Min(_row, Form.Rows.Count - 1); }
            return;
        }
        int index = widget != Entity.Null && widget.IsAlive() && widget.Has<ListRowComponent>() ? widget.Get<ListRowComponent>().Index : -1;
        switch (action)
        {
            case "stamp:level" when index >= 0 && index < _levels.Count: Form.What.Level = _levels[index]; break;
            case "stamp:pick" when index >= 0 && index < _made.Count: _chosen = _made[index] == _chosen ? Entity.Null : _made[index]; _moving = Entity.Null; break;
            case "stamp:here":
                // Where the view looks, as a place on the body below (works from Planet/System views too).
                if (Editor.EditorViewport.TryRay(new Vector2(Input.FramebufferSize.X, Input.FramebufferSize.Y) * 0.5f, out var rayO, out var rayD)
                    && _bodies.TryRayBody(rayO, rayD, out string hitBody, out double hitLat, out double hitLon, out _, out _, landableOnly: false))
                {
                    (Form.What.On, Form.What.Latitude, Form.What.Longitude) = (hitBody, Math.Round(hitLat, 5), Math.Round(hitLon, 5));
                    Form.Build(_bodies.AllBodies().ToList());
                    break;
                }
                if (!_surface.TryAhead(target.Floor, out var ahead) || !_bodies.TryCoordinates(ahead.At, out string body, out double lat, out double lon, out _)) { Say("There is no planet where you look."); break; }
                (Form.What.On, Form.What.Latitude, Form.What.Longitude) = (body, Math.Round(lat, 5), Math.Round(lon, 5));
                Form.Build(_bodies.AllBodies().ToList());
                break;
            case "stamp:round": Round(); break;
            case "stamp:still": Form.What.Velocity = Vector3.Zero; break;
            case "stamp:make":
                if (Form.What.Level.Length == 0) break;
                if (!TryStands(target, out var stands)) { Placing = true; break; }
                Make(target, stands);
                break;
            case "stamp:move" when _chosen != Entity.Null:
                _moving = _chosen;
                Form.Take(_chosen.Get<LevelStampComponent>());
                if (Form.What.On.Length == 0) (Form.Spot, Form.What.Height) = (StampSpot.Mouse, 0.0);
                Form.Build(_bodies.AllBodies().ToList());
                Say("Change where it goes, then press Move it.");
                break;
            case "stamp:go" when _chosen != Entity.Null: target.Go(_chosen, out _said); break;
            case "stamp:remove" when _chosen != Entity.Null: target.Remove(_chosen, out _said); break;
            case "stamp:go" or "stamp:move" or "stamp:remove": Say("Pick a stamp from the list first."); break;
        }
    }

    /// <summary>The speed that keeps it at its height all the way round, in the way it already goes, or east.</summary>
    private void Round()
    {
        string body = Form.What.On.Length > 0 ? Form.What.On : _bodies.TryPlanet(0, out string here, out _) ? here : string.Empty;
        double speed = _stamps.RoundSpeed(body, Form.What.Height);
        if (speed <= 0.0) { Say("There is nothing here to go round."); return; }
        var way = Form.What.Velocity with { Y = 0f };
        way = way.LengthSquared() > 1e-6f ? Vector3.Normalize(way) : Vector3.UnitX;
        Form.What.Velocity = way * (float)speed;
    }

    private void Make(ISpawnTarget target, in TransformComponent stands)
    {
        if (!target.Stamp(Form.What, stands, _moving, out _said)) return;
        _moving = Entity.Null;
    }

    /// <summary>While a click is waited for: shows it under the mouse, and stamps it there.</summary>
    public void At(in SpawnSpot spot, bool click, ISpawnTarget target)
    {
        var stands = new TransformComponent { Position = spot.At + spot.Up.ToDouble() * Form.What.Height, Rotation = spot.Turn, Scale = Vector3.One };
        bool fine = _outline.Show(Form.What, stands, out string error);
        if (!click) return;
        if (!fine) { LogWarning(error); return; }
        Make(target, stands);
        LogInfo(_said);
        Placing = false;
    }
}
