using System.Numerics;
using Asswipe.Engine.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Engine.Prototypes;

public class ChildPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;
    public ProtoId<EntityPrototype> PrototypeId { get; set; } = default;
    public Vector3 LocalPosition { get; set; } = Vector3.Zero;
    public Quaternion LocalRotation { get; set; } = Quaternion.Identity;
    public Vector3 LocalScale { get; set; } = Vector3.One;
}
