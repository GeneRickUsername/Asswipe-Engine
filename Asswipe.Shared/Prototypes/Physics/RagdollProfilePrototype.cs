using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Physics;

/// <summary>
/// Bone colliders and joints for one skeleton (<c>- type: ragdollProfile</c>), authored with the Skeleton Collider Editor.
///
/// <para>Each <see cref="BoneColliderDefinition"/> hangs a shape off a bone. The same data is used three ways:</para>
/// <list type="bullet">
/// <item>Hit detection: <see cref="Asswipe.Shared.Physics.BoneColliderMath"/> ray/sweep tests the shapes analytically against
/// the animated bones, so an animated character needs no physics bodies to be hit.</item>
/// <item>Ragdolls: BepuPhysicsSystem turns the colliders into bodies and the joints into constraints, either for one limb
/// chain (partial reaction) or for the whole skeleton (active or limp ragdoll).</item>
/// <item>Damage: <see cref="BoneColliderDefinition.Zone"/> picks the damage multiplier and which armor plates cover the hit.</item>
/// </list>
///
/// Offsets and sizes are metres in the bone's rotation frame, ignoring the bone's scale (the same convention as pose
/// effector targets), so a profile does not depend on the model's import units.
/// </summary>
public sealed class RagdollProfilePrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Entity prototype the profile was authored on (the editor opens it by default).</summary>
    public ProtoId<EntityPrototype> Skeleton = default;

    /// <summary>Total ragdoll mass in kg, split between bodies by <see cref="BoneColliderDefinition.MassFraction"/>.</summary>
    public float TotalMass = 75f;

    /// <summary>Contact friction for ragdoll bodies.</summary>
    public float Friction = 0.8f;

    /// <summary>
    /// Pose key of the relaxed (neutral body posture) pose the joints' tissue tension pulls toward while ragdolled. Author it
    /// in the Animation Editor; while it doesn't exist the hinges (knees, elbows) relax part-bent and the ball joints toward
    /// their rest.
    /// </summary>
    public string NeutralPose = "Ragdoll_Neutral";

    public List<BoneColliderDefinition> Bodies = new();

    public BoneColliderDefinition? Find(string bone)
    {
        foreach (var body in Bodies)
            if (string.Equals(body.Bone, bone, StringComparison.Ordinal)) return body;
        return null;
    }
}


