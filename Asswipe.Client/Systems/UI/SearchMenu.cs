using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.YAML;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.UI;

/// <summary>
/// The one list the editors pick from (Assets/Prototypes/UI/SearchMenu.yml): it opens under the button that was clicked, over
/// the rest of the screen, with a search field that has the keyboard. Typing part of a name leaves only the matches, Up and
/// Down (or the wheel) move through them, Enter or a click picks, and Escape or a click elsewhere closes it and changes nothing.
///
/// The host calls <see cref="Sync"/> each frame and hands its <c>&lt;prefix&gt;:menu-*</c> actions to <see cref="TryHandle"/>.
/// </summary>
public sealed class SearchMenu
{
    /// <summary>Rows shown at once.</summary>
    public const int Rows = 10;

    public const string NothingFits = "nothing matches";
    private const string Prototype = "SearchMenu", RowPrototype = "SearchMenuRow";
    private const float MinWidth = 280f, Margin = 4f;
    private static readonly Vector4 RowNormal = new(0.10f, 0.10f, 0.11f, 1f);
    private static readonly Vector4 RowCurrent = new(0.16f, 0.30f, 0.20f, 1f);
    private static readonly Vector4 RowMarked = new(0.18f, 0.24f, 0.38f, 1f);

    private readonly PrototypeManager _proto;
    private readonly WidgetInteractionSystem _interaction;
    private readonly string _pickAction, _findAction;
    private readonly List<Entity> _rows = new();
    private Entity _menu = Entity.Null, _button = Entity.Null, _search = Entity.Null, _list = Entity.Null, _count = Entity.Null;
    private IReadOnlyList<string> _items = Array.Empty<string>();
    private Action<int> _pick = _ => { };
    private Action<string>? _typedElse;
    private string _nothing = NothingFits;
    private List<int> _matches = new();
    private string _typed = string.Empty;
    private int _current, _marked, _scroll;

    public SearchMenu(PrototypeManager proto, WidgetInteractionSystem interaction, string prefix)
    {
        _proto = proto;
        _interaction = interaction;
        _pickAction = prefix + ":menu-pick";
        _findAction = prefix + ":menu-find";
    }

    public bool IsOpen => _menu.IsAlive();
    /// <summary>What is left of the list, as indices into it.</summary>
    public IReadOnlyList<int> Matches => _matches;

    public bool Contains(Vector2 point) => IsOpen && _menu.Get<WidgetRectComponent>().Contains(point);
    public bool Owns(string action) => action == _pickAction || action == _findAction;

    /// <summary>Opens the list under <paramref name="button"/>.</summary>
    /// <param name="current">The choice in use, or -1. Picking it again changes nothing.</param>
    /// <param name="typed">Takes what was typed when Enter is pressed and nothing fits it.</param>
    /// <param name="nothing">What the list says when nothing fits.</param>
    public void Open(Entity button, IReadOnlyList<string> items, int current, Action<int> pick, Action<string>? typed = null, string nothing = NothingFits)
    {
        Close();
        if (!button.IsAlive() || items.Count == 0) return;
        _menu = _proto.SpawnWidget(Prototype, parent: WidgetTree.GetRoot(button));
        if (_menu == Entity.Null) return;
        (_button, _items, _current, _pick, _typedElse, _nothing) = (button, items, current, pick, typed, nothing);
        _search = _proto.FindWidget(_menu, "MenuSearch");
        _list = _proto.FindWidget(_menu, "MenuRows");
        _count = _proto.FindWidget(_menu, "MenuCount");
        _search.Get<WidgetTextInputComponent>().Action = _findAction;
        for (int i = 0; i < Math.Min(Rows, items.Count); i++)
        {
            Entity row = _proto.SpawnWidget(RowPrototype, parent: _list);
            row.Get<WidgetClickActionComponent>().Action = _pickAction;
            _rows.Add(row);
        }
        Search(string.Empty);
        Place();
        Show();
        _interaction.Focus(_search);
    }

    /// <summary>Closes the list without picking.</summary>
    public void Close()
    {
        if (_menu.IsAlive())
        {
            if (Holds(_interaction.FocusedWidget)) _interaction.Focus(Entity.Null);
            _proto.DespawnWidget(_menu);
        }
        _menu = _button = _search = _list = _count = Entity.Null;
        _rows.Clear();
        _items = Array.Empty<string>();
        _matches = new List<int>();
    }

    /// <summary>Runs one of the menu's own actions. False when it is somebody else's.</summary>
    public bool TryHandle(string action, Entity widget, string text)
    {
        if (!Owns(action)) return false;
        if (!IsOpen) return true;
        if (action == _findAction)
        {
            if (text != _typed) Search(text);
            if (_marked < _matches.Count) Pick(_matches[_marked]);
            else if (_typedElse is { } take) { Close(); take(text); }
        }
        else if (widget.IsAlive() && widget.Has<ListRowComponent>()) Pick(widget.Get<ListRowComponent>().Index);
        return true;
    }

    private void Pick(int index)
    {
        if (index < 0 || index >= _items.Count) return;
        var (pick, current) = (_pick, _current);
        Close();
        if (index != current) pick(index);
    }

    /// <summary>The entries that have <paramref name="typed"/> somewhere in them: those that start with it first, otherwise in order.</summary>
    public static List<int> Find(IReadOnlyList<string> items, string typed)
    {
        typed = typed.Trim();
        return Enumerable.Range(0, items.Count)
            .Where(i => items[i].Contains(typed, StringComparison.OrdinalIgnoreCase))
            .OrderBy(i => items[i].StartsWith(typed, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
    }

    private void Search(string typed)
    {
        _typed = typed;
        _matches = Find(_items, typed);
        // With nothing typed the choice in use is marked, so a stray Enter keeps it.
        _marked = typed.Trim().Length == 0 ? Math.Max(0, _matches.IndexOf(_current)) : 0;
        _scroll = Math.Max(0, _marked - Rows / 2);
    }

    public void Sync()
    {
        if (!IsOpen) { if (_menu != Entity.Null) Close(); return; }
        if (!_button.IsAlive()) { Close(); return; }

        // Escape and clicks elsewhere take the keyboard away. The menu's own button closes it with its click.
        Entity focused = _interaction.FocusedWidget;
        if (focused != _button && !Holds(focused)) { Close(); return; }
        if (focused != _search && focused != _button && !Input.IsMouseButtonDown(MouseButton.Left) && !Input.IsMouseButtonReleased(MouseButton.Left))
            _interaction.Focus(_search);

        string typed = _search.Get<WidgetTextComponent>().Text ?? string.Empty;
        if (typed != _typed) Search(typed);

        int move = (Input.IsKeyRepeatingRaw(Key.Down) ? 1 : 0) - (Input.IsKeyRepeatingRaw(Key.Up) ? 1 : 0);
        if (move != 0 && _matches.Count > 0)
        {
            _marked = Math.Clamp(_marked + move, 0, _matches.Count - 1);
            _scroll = Math.Clamp(_scroll, _marked - Rows + 1, _marked);
        }
        if (Contains(Input.MousePosition)) _scroll -= (int)MathF.Round(Input.ScrollDelta.Y);
        Place();
        Show();
    }

    /// <summary>Under the button, or over it when there is no room.</summary>
    private void Place()
    {
        var button = _button.Get<WidgetRectComponent>();
        var screen = WidgetTree.GetRoot(_button).Get<WidgetRectComponent>();
        ref var rect = ref _menu.Get<WidgetRectComponent>();
        float width = MathF.Max(MinWidth, button.ComputedSize.X);
        Vector2 at = button.ComputedPosition - screen.ComputedPosition;
        float height = rect.ComputedSize.Y, under = at.Y + button.ComputedSize.Y + Margin;
        float y = under + height <= screen.ComputedSize.Y ? under : MathF.Max(0f, at.Y - height - Margin);
        rect.Size = new Vector2(width, rect.Size.Y);
        rect.Position = new Vector2(Math.Clamp(at.X, 0f, MathF.Max(0f, screen.ComputedSize.X - width)), y);
    }

    private void Show()
    {
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _matches.Count - Rows));
        for (int i = 0; i < _rows.Count; i++)
        {
            Entity row = _rows[i];
            int at = _scroll + i;
            bool used = at < _matches.Count;
            row.Get<WidgetComponent>().Visible = used;
            if (!used) continue;
            int item = _matches[at];
            ref var listRow = ref row.Get<ListRowComponent>();
            listRow.Index = item;
            listRow.Key = _items[item];
            listRow.Selected = item == _current;
            row.Get<WidgetStateColorsComponent>().Normal = at == _marked ? RowMarked : item == _current ? RowCurrent : RowNormal;
            _proto.FindWidget(row, "MenuCell").Get<WidgetTextComponent>().Text = _items[item];
        }
        _count.Get<WidgetTextComponent>().Text = _matches.Count == 0 ? _nothing : $"{_matches.Count} of {_items.Count}";
    }

    private bool Holds(Entity widget)
    {
        while (widget != Entity.Null && widget.IsAlive() && widget.Has<WidgetComponent>())
        {
            if (widget == _menu) return true;
            widget = widget.Get<WidgetComponent>().Parent;
        }
        return false;
    }
}
