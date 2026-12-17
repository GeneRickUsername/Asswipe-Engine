using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Animation;

/// <summary>
/// A single authored skeleton pose (<c>- type: pose</c> in YAML), referenced everywhere through
/// <c>ProtoId&lt;PosePrototype&gt;</c>. Bone values are <em>local</em> transforms (relative to the parent bone), the same
/// space <see cref="Components.TransformComponent"/> uses on bone entities, so a pose applies to any rig with matching
/// bone names regardless of where it stands.
///
/// Only the channels a bone entry sets are driven: leave <see cref="PoseBoneEntry.Position"/> out and the bone keeps its
/// rest position. Bones not listed keep their rest transform. The Animation Editor writes only bones that differ from rest.
///
/// Prototypes are compiled once into flat arrays by <see cref="Asswipe.Shared.Animation.PoseCache"/>; never read this
/// class per frame.
/// </summary>
public sealed class PosePrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Entity prototype the pose was authored on (the editor opens it by default). Informational at runtime.</summary>
    public ProtoId<EntityPrototype> Skeleton = default;

    /// <summary>Default crossfade (seconds) when something switches to this pose without its own duration.</summary>
    public float BlendDuration = 0.15f;

    public List<PoseBoneEntry> Bones = new();

    /// <summary>IK effector targets the pose was authored with (editor round-trip; see <see cref="PoseEffectorEntry"/>).</summary>
    public List<PoseEffectorEntry> Effectors = new();

    /// <summary>
    /// Baked finger pose for the left / right hand: the id of a hand-shape pose (<c>Hand_Fist</c>, <c>Hand_Open</c>, or
    /// any pose that keys finger bones). Its finger bones on that side (everything below <c>hand.L</c> / <c>hand.R</c>)
    /// replace this pose's own when the pose is baked. Empty: the pose's own fingers (the rest pose if it keys none).
    /// </summary>
    public string HandL = string.Empty;
    public string HandR = string.Empty;

    /// <summary>
    /// A strike pose's target, captured by the Animation Editor from its three strike points (high, middle, low): the band
    /// the blow goes to, the limbs that land it and where each sits off the point. Null: not a strike pose.
    /// </summary>
    public PoseStrike? Strike;
}

/// <summary>Where a strike pose lands (see <see cref="PosePrototype.Strike"/> and <c>Asswipe.Shared.Combat.StrikeZones</c>).</summary>
public sealed class PoseStrike
{
    /// <summary>High (the head), middle (the trunk) or low (the groin and legs).</summary>
    public Asswipe.Shared.Prototypes.Combat.AttackHeight Band = Asswipe.Shared.Prototypes.Combat.AttackHeight.Mid;
    /// <summary>Distance (m, centre to centre) to the opponent the blow is made for: a press prefers the strikes made for
    /// the distance it is at. 0: any distance.</summary>
    public float Distance;
    /// <summary>The limbs inside the band's sphere: each lands the blow (a fist, both hands in a clap, the head in a
    /// headbutt).</summary>
    public List<PoseStrikeEffector> Effectors = new();
}

/// <summary>A limb that lands a strike: its bone (the fist, foot, elbow, knee or head) and where it sits off the band's
/// point, in the body's frame (x right, y up, z forward; m). In a fight it converges on the opponent's vital spot plus this
/// offset (its turn comes from the look, not stored).</summary>
public sealed class PoseStrikeEffector
{
    public string Bone = string.Empty;
    public Vector3 Offset;
    /// <summary>From the bone (the hand) to the tip of the weapon it holds, in the body's frame, as posed. Not zero: the
    /// weapon's tip is what lands the blow, so <see cref="Offset"/> is the tip's offset from the band's point and the hand
    /// is sent to the vital spot plus the offset minus this. Zero: the bone itself lands it (fists, claws, feet).</summary>
    public Vector3 Tip;
}

public sealed class PoseBoneEntry
{
    public string Bone = string.Empty;

    /// <summary>Local rotation. Quaternion [x, y, z, w] or Euler degrees [pitch, yaw, roll].</summary>
    public Quaternion? Rotation;

    /// <summary>Local position, in the parent bone's units. Omit to keep the rest position.</summary>
    public Vector3? Position;

    /// <summary>Local scale. Omit to keep the rest scale.</summary>
    public Vector3? Scale;

    /// <summary>Per-bone influence 0..1 (masks, partial poses).</summary>
    public float Weight = 1f;
}

/// <summary>
/// An IK target stored with a pose. <see cref="Target"/> is in metres relative to the rig root, in the root's rotation
/// frame but <em>not</em> its scale (the same convention as <c>ProceduralGaitLimbData.RestLocalOffset</c>), so it is
/// independent of the model's import units.
/// </summary>
public sealed class PoseEffectorEntry
{
    public string Bone = string.Empty;

    /// <summary>Top bone of the IK chain. Empty = <see cref="ParentHops"/> parents above <see cref="Bone"/>.</summary>
    public string SourceBone = string.Empty;

    public int ParentHops = 2;

    /// <summary>The source bone stays as posed; only the bones below it turn (see <c>FabrikChainSpec.HoldSource</c>).</summary>
    public bool HoldSource;

    public Vector3 Target;

    /// <summary>
    /// Optional target rotation of the effector bone, in the rig root's rotation frame (quaternion [x, y, z, w] or Euler
    /// degrees). Null = position only: the bone keeps its animated local rotation.
    /// </summary>
    public Quaternion? Rotation;

    /// <summary>
    /// Optional pole vector: a point, in the same rig frame as <see cref="Target"/>, the chain's middle joint (the elbow or
    /// knee: the joint just above the effector bone) bends toward. Null = the solver keeps the bend the pose gives it.
    /// </summary>
    public Vector3? Pole;
}
