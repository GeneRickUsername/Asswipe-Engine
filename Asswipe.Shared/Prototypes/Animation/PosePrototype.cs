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


