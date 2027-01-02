using Asswipe.Client.Systems.UI;

namespace Asswipe.Client.Systems.Editor;

/// <summary>One searchable list of an editor: the button that opens it and where its choices come from.</summary>
public sealed class EditorDropdown
{
    public string Id = string.Empty;
    /// <summary>Name of the button (an AnimEditorDropButton) in the screen.</summary>
    public string ButtonName = string.Empty;
    public Entity Button = Entity.Null;
    public bool Open;
    public Func<IReadOnlyList<string>> Items = () => Array.Empty<string>();
    public Func<int> Selected = () => -1;
    public Action<int> Pick = _ => { };
    /// <summary>Takes what was typed when nothing in the list fits it, and what the list says then. Null: nothing happens.</summary>
    public Action<string>? Typed;
    public string Nothing = SearchMenu.NothingFits;
}
