using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Hands;

public struct HandsComponent : IComponent
{
    [YamlIgnore] public Entity[] Hands = [];
    public HandsComponent() { }
}

public struct HandComponent : IComponent
{
    public bool Left;
    [YamlIgnore] public Entity Held = Entity.Null;
    public HandComponent() { }
}

public struct ActiveHandComponent : IComponent
{
    [YamlIgnore] public Entity Hand = Entity.Null;
    public ActiveHandComponent() { }
}
