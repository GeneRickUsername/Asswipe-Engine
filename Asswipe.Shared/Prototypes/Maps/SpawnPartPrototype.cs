using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Maps;

/// <summary>Something maps are built from, as the spawn menu offers it (<c>- type: spawnPart</c>).</summary>
public sealed class SpawnPartPrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;

    public string Title = string.Empty;
    /// <summary>The entity prototype that is put down.</summary>
    public string Entity = string.Empty;
    /// <summary>Where in the menu it comes.</summary>
    public int Place;
    /// <summary>How far (m) its middle is over the surface it stands on.</summary>
    public float Lift;
    /// <summary>How it leans to begin with (degrees: pitch, yaw, roll).</summary>
    public Vector3 Turn;
}
