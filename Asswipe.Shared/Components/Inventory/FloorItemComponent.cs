using Asswipe.Shared.Data.Gravity;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>An item entity lying in the world (<c>- type: FloorItem</c>) that a character can pick up by interacting with it.</summary>
public struct FloorItemComponent : IComponent
{
    [YamlDotNet.Serialization.YamlIgnore] public bool Falling;
    [YamlDotNet.Serialization.YamlIgnore] public Landing To;
    [YamlDotNet.Serialization.YamlIgnore] public double Gravity, Speed;
}
