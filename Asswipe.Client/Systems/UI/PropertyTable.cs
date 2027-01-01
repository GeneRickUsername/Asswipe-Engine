using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.UI;

/// <summary>
/// An editable property table for editor panels: every property of the current selection is a row with its name and its value.
///
/// <list type="bullet">
/// <item>A number or a text is a field: type a value and press Enter. Numbers are read in the unit the cell shows (a cell
/// showing "12.0 mm" takes millimetres).</item>
/// <item>A value picked from a list (enums, yes/no, bones, sockets) is a button that opens the shared <see cref="SearchMenu"/>.</item>
/// <item>Clicking a name selects the row. Rows past the visible height scroll with the mouse wheel over the table.</item>
/// </list>
///
/// The host editor owns the rows (<see cref="Row"/>), calls <see cref="Sync"/> each frame, and forwards its
/// <c>&lt;prefix&gt;:prop-*</c> click and submit actions to <see cref="TryHandle"/>. Widgets come from the PropTableHeader /
/// PropTableRow prototypes (Assets/Prototypes/UI/PropertyTable.yml).
/// </summary>
public sealed class PropertyTable
{
    /// <summary>
    /// One property. <paramref name="SetNumber"/> takes a typed number in storage units; <paramref name="SetText"/> takes typed
    /// text and returns false if it can't use it. With <paramref name="Choices"/> the value is picked from that list, and
    /// <paramref name="Choose"/> gets the index. With none of them it is only shown.
    /// </summary>
    public sealed record Row(string Name, Func<string> Show, Action<float>? SetNumber = null, Func<string, bool>? SetText = null,
        Func<IReadOnlyList<string>>? Choices = null, Action<int>? Choose = null)
    {
        /// <summary>One of the strings of a list.</summary>
        public static Row Of(string name, Func<string> get, Func<IReadOnlyList<string>> choices, Action<string> set) =>
            new(name, get, Choices: choices, Choose: i => { var all = choices(); if (i < all.Count) set(all[i]); });

        public static Row Of<T>(string name, Func<T> get, Action<T> set) where T : struct, Enum =>
            new(name, () => get().ToString(), Choices: Enum.GetNames<T>, Choose: i => set(Enum.Parse<T>(Enum.GetNames<T>()[i])));

        public static Row Flag(string name, Func<bool> get, Action<bool> set, string yes = "yes", string no = "no") =>
            new(name, () => get() ? yes : no, Choices: () => new[] { yes, no }, Choose: i => set(i == 0));

        public bool ReadOnly => SetNumber == null && SetText == null && Choices == null;
    }

    public const string RowPrototype = "PropTableRow";
    public const string HeaderPrototype = "PropTableHeader";

    private static readonly Vector4 RowEven = new(0.08f, 0.08f, 0.09f, 1f);
    private static readonly Vector4 RowOdd = new(0.105f, 0.105f, 0.115f, 1f);
    private static readonly Vector4 RowSelected = new(0.16f, 0.22f, 0.34f, 1f);
    private static readonly Vector4 NameNormal = new(0.72f, 0.72f, 0.76f, 1f);
    private static readonly Vector4 NameSelected = new(1.0f, 0.78f, 0.25f, 1f);

    private readonly PrototypeManager _proto;
    private readonly WidgetInteractionSystem _interaction;
    private readonly SearchMenu _menu;
    private readonly string _prefix;
    private readonly int _visibleRows;
    private readonly float _nameWidth, _valueWidth;
    private readonly List<Entity> _rows = new();
    private Entity _container = Entity.Null;
    private Entity _header = Entity.Null;
    private int _scroll, _menuRow = -1;
    private bool _picked;
    /// <summary>A row that was given something it can't take says so in place of its name for a moment.</summary>
    private int _refusedRow = -1;
    private long _refusedAt;
    private static readonly Vector4 NameRefused = new(1f, 0.45f, 0.35f, 1f);

    /// <param name="prefix">The host's action prefix (<c>ik</c>, <c>wpn</c>, <c>anim</c>): rows raise <c>prefix:prop-select</c>,
    /// <c>prefix:prop-open</c> and <c>prefix:prop-set</c>, and the open list <c>prefix:prop:menu-*</c>.</param>
    public PropertyTable(PrototypeManager proto, WidgetInteractionSystem interaction, string prefix, int visibleRows = 10, float nameWidth = 128f, float valueWidth = 160f)
    {
        _proto = proto;
        _interaction = interaction;
        _menu = new SearchMenu(proto, interaction, prefix + ":prop");
        _prefix = prefix;
        _visibleRows = Math.Max(1, visibleRows);
        _nameWidth = nameWidth;
        _valueWidth = valueWidth;
    }

    public string SelectAction => _prefix + ":prop-select";
    public string OpenAction => _prefix + ":prop-open";
    public string SetAction => _prefix + ":prop-set";

    /// <summary>Row widgets currently shown (tests).</summary>
    public IReadOnlyList<Entity> RowWidgets => _rows;
    public int Scroll => _scroll;

    /// <summary>True for the actions this table raises.</summary>
    public bool Owns(string action) =>
        action == SelectAction || action == OpenAction || action == SetAction || _menu.Owns(action);

    /// <summary>Forget the widgets (the host's panel was rebuilt or closed).</summary>
    public void Detach()
    {
        _menu.Close();
        _rows.Clear();
        _container = Entity.Null;
        _header = Entity.Null;
        _scroll = 0;
    }

    /// <summary>
    /// Shows <paramref name="rows"/> in <paramref name="container"/>, highlighting <paramref name="selected"/>. Values of a
    /// field being typed into are left alone. Scrolls with the wheel over the table and keeps the selection in view.
    /// </summary>
    public void Sync(Entity container, IReadOnlyList<Row> rows, int selected)
    {
        _menu.Sync();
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
            Bind(row, "Pick", OpenAction);
            Entity value = _proto.FindWidget(row, "Value");
            if (value.IsAlive() && value.Has<WidgetTextInputComponent>()) value.Get<WidgetTextInputComponent>().Action = SetAction;
            _rows.Add(row);
        }

        // Wheel over the table scrolls it.
        int maxScroll = Math.Max(0, rows.Count - _visibleRows);
        float wheel = Input.ScrollDelta.Y;
        if (wheel != 0f && !_menu.Contains(Input.MousePosition) && container.Has<WidgetRectComponent>() && container.Get<WidgetRectComponent>().Contains(Input.MousePosition))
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
                if (i == _refusedRow && System.Diagnostics.Stopwatch.GetElapsedTime(_refusedAt).TotalSeconds < 2.0)
                    (text.Text, text.Color) = (rows[i].SetNumber != null ? "Needs a number" : "Can't be that", NameRefused);
            }
            Entity value = _proto.FindWidget(row, "Value");
            Entity pick = _proto.FindWidget(row, "Pick");
            // Only the cell that fits the row shows. A value nobody can set is a button that opens nothing.
            bool typed = rows[i].SetNumber != null || rows[i].SetText != null;
            bool listed = rows[i].Choices != null;
            value.Get<WidgetComponent>().Visible = typed && !listed;
            pick.Get<WidgetComponent>().Visible = listed || !typed;
            pick.Get<WidgetTextComponent>().Text = listed ? SafeShow(rows[i]) + "  v" : SafeShow(rows[i]);
            if (value != _interaction.FocusedWidget) value.Get<WidgetTextComponent>().Text = SafeShow(rows[i]);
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
        if (_menu.Owns(action))
        {
            // The list stays with the row it was opened for, whatever is selected by now.
            row = _menuRow;
            if (row < 0 || row >= rows.Count) { _menu.Close(); return false; }
            _picked = false;
            _menu.TryHandle(action, widget, text);
            changed = _picked;
            return true;
        }
        if (!widget.IsAlive() || !widget.Has<ListRowComponent>()) return false;
        row = widget.Get<ListRowComponent>().Index;
        if (row < 0 || row >= rows.Count) return false;
        var r = rows[row];

        if (action == OpenAction)
        {
            bool open = !(_menu.IsOpen && _menuRow == row);
            _menu.Close();
            if (!open || r.Choices == null || r.Choose == null) return true;
            var choices = r.Choices();
            _menuRow = row;
            _menu.Open(widget, choices, Current(choices, SafeShow(r)), i => { r.Choose(i); _picked = true; });
        }
        else if (action == SetAction)
        {
            changed = Apply(r, text);
            (_refusedRow, _refusedAt) = (changed ? -1 : row, System.Diagnostics.Stopwatch.GetTimestamp());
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
        if (r.Choices == null || r.Choose == null) return false;
        int hit = Current(r.Choices(), text);
        if (hit < 0) return false;
        r.Choose(hit);
        return true;
    }

    private static int Current(IReadOnlyList<string> choices, string shown)
    {
        for (int i = 0; i < choices.Count; i++)
            if (string.Equals(choices[i], shown, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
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

    private static string SafeShow(Row r)
    {
        try { return r.Show(); }
        catch (Exception) { return "?"; }
    }

    private void SizeCells(Entity row)
    {
        Resize(_proto.FindWidget(row, "Name"), _nameWidth);
        Resize(_proto.FindWidget(row, "Value"), _valueWidth);
        Resize(_proto.FindWidget(row, "Pick"), _valueWidth);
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
        foreach (var cell in new[] { "Name", "Value", "Pick" })
        {
            Entity w = _proto.FindWidget(row, cell);
            if (w.IsAlive() && w.Has<ListRowComponent>()) w.Get<ListRowComponent>().Index = index;
        }
    }
}
