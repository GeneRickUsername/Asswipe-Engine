using Asswipe.Shared.Craft;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Prototypes.Craft;

/// <summary>
/// Something that the Hull Editor can stamp into a hull, such as a hatch, or a wheelhouse with its windows and door. New ones only need
/// a file in <c>Assets/Prototypes/Craft</c>.
/// </summary>
public sealed class HullStampPrototype : IPrototype
{
    [YamlDotNet.Serialization.YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    /// <summary>The heading that it is listed under, and its place there.</summary>
    public string Group { get; set; } = "Openings";
    public int Order { get; set; }

    public HullStamp Stamp { get; set; } = new();
    /// <summary>What is stamped into the stamp. Their places are from the middle of its foot: x to the right, y forward, z up.</summary>
    public List<HullStampPart> Parts { get; set; } = [];
}

/// <summary>Another <see cref="HullStampPrototype"/> on one.</summary>
public sealed class HullStampPart
{
    public string Use { get; set; } = string.Empty;
    public System.Numerics.Vector3 At { get; set; }
    public System.Numerics.Vector3 Out { get; set; }
    public bool Mirror { get; set; }
    /// <summary>Instead of the width and height of <see cref="Use"/>. 0: the same.</summary>
    public float Width { get; set; }
    public float Height { get; set; }
}
