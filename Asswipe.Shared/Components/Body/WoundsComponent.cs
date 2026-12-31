using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>The wounds of a body. WoundSystem adds it to everything that can be hurt.</summary>
[NotReplicated]
public struct WoundsComponent : IComponent
{
    [YamlIgnore] public WoundList List;
}
