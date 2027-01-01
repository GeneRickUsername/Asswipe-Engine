using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// An editor's searchable lists. Each has a button in the screen whose click action is <c>&lt;prefix&gt;:&lt;id&gt;-dropdown</c>,
/// and all of them open the same <see cref="SearchMenu"/>, so one is open at a time. The editor adds its lists, attaches them to
/// its screen, calls <see cref="Sync"/> each frame and hands its actions to <see cref="TryHandle"/> first.
/// </summary>
public sealed class EditorDropdowns
{
    private readonly PrototypeManager _proto;
    private readonly string _prefix;
    private readonly SearchMenu _menu;
    private readonly List<EditorDropdown> _all = new();

    public EditorDropdowns(PrototypeManager proto, WidgetInteractionSystem interaction, string prefix)
    {
        _proto = proto;
        _prefix = prefix;
        _menu = new SearchMenu(proto, interaction, prefix);
    }

    public SearchMenu Menu => _menu;
    public bool IsOpen => _menu.IsOpen;
    /// <summary>The open list is under the mouse, so the wheel and clicks are its.</summary>
    public bool Contains(Vector2 point) => _menu.Contains(point);

    public EditorDropdown Add(string id, string buttonName, Func<IReadOnlyList<string>> items, Func<int> selected, Action<int> pick)
    {
        var d = new EditorDropdown { Id = id, ButtonName = buttonName, Items = items, Selected = selected, Pick = pick };
        _all.Add(d);
        return d;
    }

    public void Attach(Entity root)
    {
        Close();
        foreach (var d in _all) d.Button = _proto.FindWidget(root, d.ButtonName);
    }

    public void Detach()
    {
        Close();
        foreach (var d in _all) d.Button = Entity.Null;
    }

    public void Close()
    {
        _menu.Close();
        foreach (var d in _all) d.Open = false;
    }

    public void Toggle(EditorDropdown d)
    {
        bool open = !d.Open;
        Close();
        if (!open) return;
        _menu.Open(d.Button, d.Items(), d.Selected(), d.Pick, d.Typed, d.Nothing);
        d.Open = _menu.IsOpen;
    }

    /// <summary>Opens a list or picks from the open one. False when the action isn't one of these.</summary>
    public bool TryHandle(string action, Entity widget, string text)
    {
        if (_all.Find(d => action == $"{_prefix}:{d.Id}-dropdown") is { } clicked)
        {
            Toggle(clicked);
            return true;
        }
        if (!_menu.TryHandle(action, widget, text)) return false;
        SyncOpen();
        return true;
    }

    public void Sync()
    {
        _menu.Sync();
        SyncOpen();
    }

    private void SyncOpen()
    {
        if (!_menu.IsOpen) foreach (var d in _all) d.Open = false;
        foreach (var d in _all) Mark(d);
    }

    private const string ClosedMark = "   v", OpenMark = "   ^";

    /// <summary>Ends the button's text, which the editor sets, with an arrow that says there is a list.</summary>
    private static void Mark(EditorDropdown d)
    {
        if (!d.Button.IsAlive() || !d.Button.Has<WidgetTextComponent>()) return;
        ref var text = ref d.Button.Get<WidgetTextComponent>();
        string plain = text.Text ?? string.Empty;
        if (plain.EndsWith(ClosedMark, StringComparison.Ordinal) || plain.EndsWith(OpenMark, StringComparison.Ordinal)) plain = plain[..^ClosedMark.Length];
        text.Text = plain + (d.Open ? OpenMark : ClosedMark);
    }
}
