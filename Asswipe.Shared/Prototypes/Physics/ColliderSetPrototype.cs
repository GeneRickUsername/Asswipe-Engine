using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Physics;

/// <summary>
/// A list of collision shapes for one entity (<c>- type: colliderSet</c>), authored with the Collider Editor. The shapes are
/// placed relative to the entity's transform (offset/rotation in the entity frame, metres) and built into one Bepu compound
/// shape on a single body or static, so a static mesh can be covered by several boxes/spheres/capsules/cylinders.
///
/// <para>The shape definitions are the same <see cref="BoneColliderDefinition"/>s skeletal ragdoll profiles use; their
/// <c>bone</c>, <c>zone</c>, <c>joint</c> and <c>massFraction</c> fields are ignored here except that
/// <c>massFraction</c> weights how <see cref="Mass"/> is split between shapes of a dynamic body.</para>
/// </summary>
public sealed class ColliderSetPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Entity prototype the set was authored on (the editor opens it by default).</summary>
    public ProtoId<EntityPrototype> Entity = default;

    /// <summary>Total mass (kg) when the set is used on a dynamic body.</summary>
    public float Mass = 10f;

    public float Friction = 0.8f;

    public List<BoneColliderDefinition> Colliders = new();
}
