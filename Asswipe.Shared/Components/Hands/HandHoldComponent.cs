using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Hands;

/// <summary>On a hand that has hold of part of a body. A hand holds this or an item, never both.</summary>
[NotReplicated]
public struct HandHoldComponent : IComponent
{
    [YamlIgnore] public Entity Body, Part;
}
