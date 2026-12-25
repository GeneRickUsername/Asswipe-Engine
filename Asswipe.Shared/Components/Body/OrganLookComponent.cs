using Asswipe.Shared.Network;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Body;

/// <summary>An organ that can be seen in its body, such as an eye. It looks like the loose part that it would be.</summary>
[NotReplicated]
public struct OrganLookComponent : IComponent
{
    /// <summary>The loose part of the body's own organ. One that was put in looks like its own item, if it has one.</summary>
    public ProtoId<EntityPrototype> Own;
    /// <summary>The scale that shows the model at its size on this bone.</summary>
    public float Size;
    /// <summary>The part it looks like now. Empty: nothing is there.</summary>
    public string Shown;
}
