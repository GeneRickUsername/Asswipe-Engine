using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>Armor a character wears (<c>- type: Armor</c>). The same component drives players and enemies.</summary>
public struct ArmorComponent : IComponent
{
    public ProtoId<ArmorProfilePrototype> Profile;

    /// <summary>Per-plate integrity (1 = new, 0 = destroyed), indexed like the profile's plates. Filled on first hit.</summary>
    [YamlIgnore] public float[]? Integrity;

    public ArmorComponent() { Profile = default; Integrity = null; }
}
