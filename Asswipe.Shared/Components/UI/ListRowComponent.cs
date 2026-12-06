namespace Asswipe.Shared.Components.UI;

/// <summary>
/// A pooled row inside a list view (server list, profiler table, entity list). The owning system writes
/// <see cref="Key"/> (what the row currently shows) and reacts to clicks on the row.
/// </summary>
public struct ListRowComponent : IComponent
{
    public string List;
    public int Index;

    [YamlDotNet.Serialization.YamlIgnore] public string Key;
    [YamlDotNet.Serialization.YamlIgnore] public bool Selected;

    public ListRowComponent()
    {
        List = string.Empty;
        Index = 0;
        Key = string.Empty;
        Selected = false;
    }
}
