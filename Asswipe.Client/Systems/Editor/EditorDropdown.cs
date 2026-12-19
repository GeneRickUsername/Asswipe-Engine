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

