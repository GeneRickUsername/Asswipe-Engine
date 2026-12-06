namespace Asswipe.Shared.Components.UI;

/// <summary>
/// Core widget node. Added automatically to every entity spawned from a WidgetPrototype and links
/// the widget into its tree. Systems walk the tree from <see cref="WidgetRootComponent"/> entities.
/// </summary>
public struct WidgetComponent : IComponent
{
    /// <summary>Optional name for lookups (PrototypeManager.FindWidget).</summary>
    public string Name;

    /// <summary>Id of the WidgetPrototype this node came from (empty for inline nodes).</summary>
    public string PrototypeId;

    /// <summary>Hidden widgets (and their subtree) are skipped by layout, hit-testing and rendering.</summary>
    public bool Visible;

    [YamlDotNet.Serialization.YamlIgnore] public Entity Parent;
    [YamlDotNet.Serialization.YamlIgnore] public List<Entity> Children;
    [YamlDotNet.Serialization.YamlIgnore] public int Depth;

    public WidgetComponent()
    {
        Name = string.Empty;
        PrototypeId = string.Empty;
        Visible = true;
        Parent = Entity.Null;
        Children = new List<Entity>();
        Depth = 0;
    }
}
