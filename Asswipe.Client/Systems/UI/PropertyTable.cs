using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.UI;

/// <summary>
/// An editable property table for editor panels: every property of the current selection is a row with its name, its
/// value and - / + steppers, all visible at once instead of one property at a time behind prev/next arrows.
///
/// <list type="bullet">
/// <item>The value cell is a text field: type a value and press Enter. Numbers are read in the unit the cell shows
/// (a cell showing "12.0 mm" takes millimetres); names (enums, yes/no, socket names) are matched against what the
/// steppers cycle through.</item>
/// <item>- / + step the value like the old arrows; clicking a name selects the row (the selection is what keyboard
/// and gizmo shortcuts act on).</item>
/// <item>Rows past the visible height scroll with the mouse wheel over the table.</item>
/// </list>
///
/// The host editor owns the rows (<see cref="Row"/>: name, display, step, optional setters), calls
/// <see cref="Sync"/> when its UI refreshes, and forwards its <c>&lt;prefix&gt;:prop-*</c> click and submit actions to
/// <see cref="TryHandle"/>. Widgets come from the PropTableHeader / PropTableRow prototypes (Assets/Prototypes/UI/PropertyTable.yml).
/// </summary>
public sealed class PropertyTable
{
    /// <summary>
    /// One property. <paramref name="Step"/> moves it by -1/+1 (fine or coarse, as the editor decides).
    /// <paramref name="SetNumber"/> takes a typed number in storage units; <paramref name="SetText"/> takes typed text and
    /// returns false if it can't use it. With neither, typed text is matched by stepping through the values.
    /// </summary>
    public sealed record Row(string Name, Func<string> Show, Action<int> Step, Action<float>? SetNumber = null, Func<string, bool>? SetText = null);

    public const string RowPrototype = "PropTableRow";
    public const string HeaderPrototype = "PropTableHeader";

    private static readonly Vector4 RowEven = new(0.08f, 0.08f, 0.09f, 1f);
    private static readonly Vector4 RowOdd = new(0.105f, 0.105f, 0.115f, 1f);
    private static readonly Vector4 RowSelected = new(0.16f, 0.22f, 0.34f, 1f);
    private static readonly Vector4 NameNormal = new(0.72f, 0.72f, 0.76f, 1f);
    private static readonly Vector4 NameSelected = new(1.0f, 0.78f, 0.25f, 1f);

    private readonly PrototypeManager _proto;
    private readonly string _prefix;
    private readonly int _visibleRows;
    private readonly float _nameWidth, _valueWidth;
    private readonly List<Entity> _rows = new();
    private Entity _container = Entity.Null;
    private Entity _header = Entity.Null;
    private int _scroll;

    /// <param name="prefix">The host's action prefix (<c>ik</c>, <c>wpn</c>, <c>anim</c>): rows raise <c>prefix:prop-select</c>,
    /// <c>prefix:prop-dec</c>, <c>prefix:prop-inc</c> and <c>prefix:prop-set</c>.</param>
    public PropertyTable(PrototypeManager proto, string prefix, int visibleRows = 10, float nameWidth = 128f, float valueWidth = 104f)
    {
        _proto = proto;
        _prefix = prefix;
        _visibleRows = Math.Max(1, visibleRows);
        _nameWidth = nameWidth;
        _valueWidth = valueWidth;
    }

    public string SelectAction => _prefix + ":prop-select";
    public string DecAction => _prefix + ":prop-dec";
    public string IncAction => _prefix + ":prop-inc";
    public string SetAction => _prefix + ":prop-set";

    /// <summary>Row widgets currently shown (tests).</summary>
    public IReadOnlyList<Entity> RowWidgets => _rows;
    public int Scroll => _scroll;

    /// <summary>True for the actions this table raises.</summary>
    public bool Owns(string action) =>
        action == SelectAction || action == DecAction || action == IncAction || action == SetAction;

    /// <summary>Forget the widgets (the host's panel was rebuilt or closed).</summary>
    public void Detach()
    {
        _rows.Clear();
        _container = Entity.Null;
        _header = Entity.Null;
        _scroll = 0;
    }

    /// <summary>
    /// Shows <paramref name="rows"/> in <paramref name="container"/>, highlighting <paramref name="selected"/>. Values of a
    /// field being typed into are left alone. Scrolls with the wheel over the table and keeps the selection in view.
    /// </summary>
    public void Sync(Entity container, IReadOnlyList<Row> rows, int selected, Entity focused)
    {
        if (!container.IsAlive()) return;
        if (container != _container)
        {
            Detach();
            _container = container;
        }
        if (!_header.IsAlive())
        {
            _header = _proto.SpawnWidget(HeaderPrototype, parent: container);
            SizeCells(_header);
        }

        while (_rows.Count < rows.Count)
        {
            Entity row = _proto.SpawnWidget(RowPrototype, parent: container);
            SizeCells(row);
            Bind(row, "Name", SelectAction);
            Bind(row, "Dec", DecAction);
            Bind(row, "Inc", IncAction);
            Entity value = _proto.FindWidget(row, "Value");
            if (value.IsAlive() && value.Has<WidgetTextInputComponent>()) value.Get<WidgetTextInputComponent>().Action = SetAction;
            _rows.Add(row);
        }

        // Wheel over the table scrolls it.
        int maxScroll = Math.Max(0, rows.Count - _visibleRows);
        float wheel = Input.ScrollDelta.Y;
        if (wheel != 0f && container.Has<WidgetRectComponent>() && container.Get<WidgetRectComponent>().Contains(Input.MousePosition))
            _scroll -= (int)MathF.Round(wheel);
        _scroll = Math.Clamp(_scroll, 0, maxScroll);

        for (int i = 0; i < _rows.Count; i++)
        {
            Entity row = _rows[i];
            if (!row.IsAlive()) continue;
            bool shown = i < rows.Count && i >= _scroll && i < _scroll + _visibleRows;
            row.Get<WidgetComponent>().Visible = shown;
            if (i >= rows.Count) continue;

            SetIndex(row, i);
            bool isSelected = i == selected;
            if (row.Has<WidgetPanelComponent>())
                row.Get<WidgetPanelComponent>().Color = isSelected ? RowSelected : (i % 2 == 0 ? RowEven : RowOdd);
            Entity name = _proto.FindWidget(row, "Name");
            if (name.IsAlive() && name.Has<WidgetTextComponent>())
            {
                ref var text = ref name.Get<WidgetTextComponent>();
                text.Text = rows[i].Name;
                text.Color = isSelected ? NameSelected : NameNormal;
            }
            Entity value = _proto.FindWidget(row, "Value");
            if (value.IsAlive() && value != focused && value.Has<WidgetTextComponent>())
                value.Get<WidgetTextComponent>().Text = SafeShow(rows[i]);
        }
    }

    /// <summary>Keeps <paramref name="index"/> inside the visible rows.</summary>
    public void Reveal(int index)
    {
        if (index < _scroll) _scroll = index;
        else if (index >= _scroll + _visibleRows) _scroll = index - _visibleRows + 1;
        _scroll = Math.Max(0, _scroll);
    }

    /// <summary>
    /// Runs one of the table's actions. <paramref name="row"/> is the row it applied to (the selection should move
    /// there). Returns false if the action isn't the table's or names no row; <paramref name="changed"/> says whether a
    /// value changed (the host marks itself dirty and rebuilds rows whose set depends on it).
    /// </summary>
    public bool TryHandle(string action, Entity widget, string text, IReadOnlyList<Row> rows, out int row, out bool changed)
    {
        row = -1;
        changed = false;
        if (!Owns(action)) return false;
        if (!widget.IsAlive() || !widget.Has<ListRowComponent>()) return false;
        row = widget.Get<ListRowComponent>().Index;
        if (row < 0 || row >= rows.Count) return false;
        var r = rows[row];

        if (action == DecAction || action == IncAction)
        {
            r.Step(action == IncAction ? 1 : -1);
            changed = true;
        }
        else if (action == SetAction)
        {
            changed = Apply(r, text);
        }
        return true;
    }

    /// <summary>Applies typed text to a row. False if it couldn't be read.</summary>
    public static bool Apply(Row r, string text)
    {
        text = (text ?? string.Empty).Trim();
        if (text.Length == 0) return false;
        if (r.SetText != null && r.SetText(text)) return true;
        if (r.SetNumber != null && TryParseNumber(text, SafeShow(r), out float v))
        {
            r.SetNumber(v);
            return true;
        }
        return MatchByStepping(r, text);
    }

    /// <summary>
    /// Reads a typed number in the unit <paramref name="shown"/> displays (a value shown in mm or cm is typed in mm or
    /// cm; a unit typed after the number wins). Returns it in storage units (metres for lengths).
    /// </summary>
    public static bool TryParseNumber(string typed, string shown, out float value)
    {
        value = 0f;
        string t = typed.Trim().ToLowerInvariant();
        string unit = string.Empty;
        int end = t.Length;
        while (end > 0 && (char.IsLetter(t[end - 1]) || t[end - 1] == '%')) end--;
        if (end < t.Length) { unit = t[end..]; t = t[..end].Trim(); }
        if (!float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !float.IsFinite(value)) return false;
        if (unit.Length == 0) unit = ShownUnit(shown);
        value *= unit switch { "mm" => 0.001f, "cm" => 0.01f, "km" => 1000f, _ => 1f };
        return true;
    }

    private static string ShownUnit(string shown)
    {
        var parts = shown.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var p in parts)
            if (p is "mm" or "cm" or "km") return p;
        return string.Empty;
    }

    /// <summary>Enum-like values: step forward until the shown text matches what was typed (case-insensitive prefix).</summary>
    private static bool MatchByStepping(Row r, string text)
    {
        string start = SafeShow(r);
        if (Matches(start, text)) return false;
        for (int i = 0; i < 64; i++)
        {
            r.Step(1);
            string now = SafeShow(r);
            if (Matches(now, text)) return true;
            if (now == start) break; // went all the way round
        }
        // Not found: step back to where it was.
        for (int i = 0; i < 64 && SafeShow(r) != start; i++) r.Step(1);
        return false;
    }

    private static bool Matches(string shown, string typed) =>
        shown.StartsWith(typed, StringComparison.OrdinalIgnoreCase);

    private static string SafeShow(Row r)
    {
        try { return r.Show(); }
        catch (Exception) { return "?"; }
    }

    private void SizeCells(Entity row)
    {
        Resize(_proto.FindWidget(row, "Name"), _nameWidth);
        Resize(_proto.FindWidget(row, "Value"), _valueWidth);
    }

    private static void Resize(Entity cell, float width)
    {
        if (!cell.IsAlive() || !cell.Has<WidgetRectComponent>()) return;
        ref var rect = ref cell.Get<WidgetRectComponent>();
        rect.Size = new Vector2(width, rect.Size.Y);
    }

    private void Bind(Entity row, string cell, string action)
    {
        Entity w = _proto.FindWidget(row, cell);
        if (w.IsAlive() && w.Has<WidgetClickActionComponent>()) w.Get<WidgetClickActionComponent>().Action = action;
    }

    private void SetIndex(Entity row, int index)
    {
        foreach (var cell in new[] { "Name", "Value", "Dec", "Inc" })
        {
            Entity w = _proto.FindWidget(row, cell);
            if (w.IsAlive() && w.Has<ListRowComponent>()) w.Get<ListRowComponent>().Index = index;
        }
    }
}
