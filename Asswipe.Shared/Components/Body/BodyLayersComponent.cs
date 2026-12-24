using Asswipe.Shared.Network;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Body;

/// <summary>
/// The layers of a body (<c>- type: BodyLayers</c>). How hurt they are is not kept here: it is what the wounds took
/// (<see cref="WoundsComponent"/>). The hit zones of a part that isn't named work without layers.
/// </summary>
[NotReplicated]
public struct BodyLayersComponent : IComponent
{
    /// <summary>What each bone's part is, by the bone's name without its side.</summary>
    public Dictionary<string, ProtoId<BodyPartPrototype>> Parts = new(StringComparer.Ordinal);

    public BodyLayersComponent() { }
}
