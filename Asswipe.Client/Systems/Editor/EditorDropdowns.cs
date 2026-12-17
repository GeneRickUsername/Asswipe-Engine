using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.YAML;
using System.Numerics;

namespace Asswipe.Client.Systems.Editor;

/// <summary>One drop-down list: its pooled rows, scroll and where its choices come from.</summary>
public sealed class EditorDropdown
{
    public string Id = string.Empty;
    /// <summary>Name of the list widget (an AnimEditorDropList) in the screen.</summary>
    public string WidgetName = string.Empty;
    public Entity List = Entity.Null;
    public readonly List<Entity> Rows = new();
    public bool Open;
    public int Scroll;
    public Func<IReadOnlyList<string>> Items = () => Array.Empty<string>();
    public Func<int> Selected = () => -1;
    public Action<int> Pick = _ => { };
}

/// <summary>
/// The editors' shared drop-downs (Animation Editor and Weapon Editor): clicking a button opens a list of every choice (the
/// current one highlighted, the wheel scrolls it); clicking a row picks it. Only one list is open at a time. The owning editor
/// adds its drop-downs, attaches them to its screen, calls <see cref="Sync"/> each frame and sends row clicks to
/// <see cref="PickFromRow"/>. Rows are spawned from <c>rowWidget</c>, whose click action the owner listens for.
/// </summary>
public sealed class EditorDropdowns
{
    /// <summary>Rows a drop-down shows at once (the wheel scrolls through the rest).</summary>
    public const int Rows = 8;

    public static readonly Vector4 RowNormal = new(0.10f, 0.10f, 0.11f, 1f);
    public static readonly Vector4 RowSelected = new(0.16f, 0.30f, 0.20f, 1f);

    private readonly PrototypeManager _proto;
    private readonly string _rowWidget;
    private readonly Action<Entity, string> _setText;
    private readonly List<EditorDropdown> _all = new();

    public EditorDropdowns(PrototypeManager proto, string rowWidget, Action<Entity, string> setText)
    {
        _proto = proto;
        _rowWidget = rowWidget;
        _setText = setText;
    }

    public IReadOnlyList<EditorDropdown> All => _all;
    public bool Any => _all.Count > 0;

    public EditorDropdown Add(string id, string widgetName, Func<IReadOnlyList<string>> items, Func<int> selected, Action<int> pick)
    {
        var d = new EditorDropdown { Id = id, WidgetName = widgetName, Items = items, Selected = selected, Pick = pick };
        _all.Add(d);
        return d;
    }

    public void Attach(Entity root)
    {
        foreach (var d in _all)
        {
            d.List = _proto.FindWidget(root, d.WidgetName);
            d.Rows.Clear();
            d.Open = false;
            d.Scroll = 0;
        }
    }

    public void Detach()
    {
        foreach (var d in _all)
        {
            d.List = Entity.Null;
            d.Rows.Clear();
            d.Open = false;
        }
    }

    /// <summary>Opens or closes a drop-down, scrolled so the current choice is in view; the others close.</summary>
    public void Toggle(EditorDropdown d)
    {
        var items = d.Items();
        bool open = !d.Open && items.Count > 0;
        foreach (var other in _all) other.Open = false;
        d.Open = open;
        int current = d.Selected();
        if (open && current >= 0)
            d.Scroll = Math.Clamp(current - Rows / 2, 0, Math.Max(0, items.Count - Rows));
    }

    /// <summary>A row was clicked: picks that choice in the row's drop-down and closes the list. False when it wasn't a row.</summary>
    public bool PickFromRow(Entity widget)
    {
        if (!widget.IsAlive() || !widget.Has<ListRowComponent>()) return false;
        var row = widget.Get<ListRowComponent>();
        var d = _all.Find(x => x.Id == row.List);
        if (d == null || row.Index < 0 || row.Index >= d.Items().Count) return false;
        d.Open = false;
        d.Pick(row.Index);
        return true;
    }

    public void Sync()
    {
        foreach (var d in _all) Sync(d);
    }

    /// <summary>Shows an open list (pooled rows; the window of <see cref="Rows"/> the wheel scrolls).</summary>
    private void Sync(EditorDropdown d)
    {
        if (!d.List.IsAlive()) return;
        d.List.Get<WidgetComponent>().Visible = d.Open;
        if (!d.Open) return;

        var items = d.Items();
        int maxScroll = Math.Max(0, items.Count - Rows);
        float wheel = Input.ScrollDelta.Y;
        if (wheel != 0f && d.List.Has<WidgetRectComponent>() && d.List.Get<WidgetRectComponent>().Contains(Input.MousePosition))
            d.Scroll -= (int)MathF.Round(wheel);
        d.Scroll = Math.Clamp(d.Scroll, 0, maxScroll);

        int shown = Math.Min(Rows, items.Count);
        while (d.Rows.Count < shown)
        {
            Entity row = _proto.SpawnWidget(_rowWidget, parent: d.List);
            if (row == Entity.Null) break;
            d.Rows.Add(row);
        }

        int selected = d.Selected();
        for (int i = 0; i < d.Rows.Count; i++)
        {
            Entity row = d.Rows[i];
            if (!row.IsAlive()) continue;
            int index = d.Scroll + i;
            bool used = i < shown && index < items.Count;
            row.Get<WidgetComponent>().Visible = used;
            if (!used) continue;

            ref var listRow = ref row.Get<ListRowComponent>();
            listRow.List = d.Id;
            listRow.Index = index;
            listRow.Key = items[index];
            listRow.Selected = index == selected;
            if (row.Has<WidgetStateColorsComponent>())
                row.Get<WidgetStateColorsComponent>().Normal = listRow.Selected ? RowSelected : RowNormal;
            _setText(_proto.FindWidget(row, "DropCell"), items[index]);
        }
    }

    /// <summary>The text an open/closed drop-down's button ends with.</summary>
    public static string Arrow(EditorDropdown d) => d.Open ? "   ^" : "   v";
}
