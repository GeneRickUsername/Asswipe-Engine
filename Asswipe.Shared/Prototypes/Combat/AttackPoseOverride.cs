using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// One body half of an attack's animation: a windup pose blended in over the windup, a strike pose snapped to over the
/// active window (overshooting by <see cref="Overshoot"/> for follow-through), and both eased out over the recovery.
/// Poses are <see cref="PosePrototype"/> assets (Assets/Prototypes/Poses), so they can be re-authored in the Animation Editor.
/// </summary>
public sealed class AttackPoseOverride
{
    public ProtoId<PosePrototype> Windup = default;
    public ProtoId<PosePrototype> Strike = default;
    /// <summary>Follow-through past the strike pose at the end of the active window (0 = none, 0.2 = 20%).</summary>
    public float Overshoot = 0.15f;
    /// <summary>Overall weight of this half's override (lets a light jab only partly override the walk's arms).</summary>
    public float Weight = 1f;
}

