using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;

namespace Asswipe.Systems.Physics;

/// <summary>
/// Step 1 of the active-ragdoll balance (Physics / -16, before <see cref="CapturePointStepSystem"/>): a blow makes the
/// body compliant where it landed. The hit sets the rig's <see cref="PainStateComponent"/>, and the joint servos of the
/// struck limb (and its parents up to the pelvis) and of the spine drop their spring frequency from
/// <see cref="BaseFrequency"/> toward <see cref="HitFrequency"/>, so the upper body whips with the hit while it still
/// loosely tracks the blended pose. As the pain decays the frequencies lerp back up. RagdollSystem writes them into each
/// joint's <c>AngularServo</c> (<c>SpringSettings.Frequency</c>) with the pose + FABRIK target.
/// </summary>
public sealed class ImpactComplianceSystem : EntitySystem
{
    [Dependency] private RagdollSystem _ragdolls = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Physics;
    public override int Order => -16;

    /// <summary>Servo spring frequency (Hz) of a joint nothing has hurt.</summary>
    public float BaseFrequency { get; set; } = 14f;
    /// <summary>The pelvis' upright servo frequency (Hz) unhurt: softer than the joints, it only leans the body back up.</summary>
    public float PelvisFrequency { get; set; } = 12f;
    /// <summary>Frequency (Hz) the struck arm, trunk, neck and head drop to at full pain.</summary>
    public float HitFrequency { get; set; } = 3f;
    /// <summary>Frequency (Hz) a struck leg drops to at full pain: the leg still has to carry the body.</summary>
    public float LegHitFrequency { get; set; } = 7f;
    /// <summary>Share of the drop the spine and chest take from a blow anywhere (the trunk whips with every hit).</summary>
    public float SpineCompliance { get; set; } = 0.75f;
    /// <summary>A blow of this impulse (N·s) hurts fully (PainIntensity 1).</summary>
    public float FullPainImpulse { get; set; } = 40f;
    /// <summary>PainIntensity lost per second.</summary>
    public float PainDecay { get; set; } = 0.45f;
    /// <summary>How fast (1/s) a frequency climbs back toward its target; a drop is immediate.</summary>
    public float RecoveryRate { get; set; } = 3f;

    /// <summary>Hits that made a body compliant (tests, debug).</summary>
    public int Hits { get; private set; }

    private readonly QueryDescription _painQuery = new QueryDescription().WithAll<PainStateComponent>();
    private readonly QueryDescription _rigQuery = new QueryDescription().WithAll<ActiveRagdollRigComponent>();

    [Event]
    public void OnCharacterHit(ref CharacterHitEvent ev)
    {
        Entity target = ev.Target;
        if (!SkeletonHierarchy.IsAlive(target) || !target.Has<RagdollComponent>() || ev.Impulse <= 0f) return;
        if (target.Has<HitReactionComponent>() && target.Get<HitReactionComponent>().Dead) return;
        if (!target.Has<PainStateComponent>()) AddComponent(target, new PainStateComponent { ClutchingPart = "" });
        ref var pain = ref target.Get<PainStateComponent>();
        float intensity = Math.Clamp(ev.Impulse / MathF.Max(1f, FullPainImpulse), 0f, 1f);
        // The newest blow that hurts at least about as much takes over where it hurts.
        if (intensity >= pain.PainIntensity * 0.5f || string.IsNullOrEmpty(pain.ClutchingPart))
        {
            pain.ClutchingPart = ev.Bone;
            pain.WorldHitPoint = ev.Point;
            pain.HasInjuredBody = false;
            pain.InjuredJoints = JointsFrom(ev.Bone);
        }
        pain.PainIntensity = MathF.Max(pain.PainIntensity, intensity);
        ResolveInjuredBody(target, ref pain);
        Hits++;
    }

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        Core.World.Query(in _painQuery, (Entity e, ref PainStateComponent pain) =>
        {
            pain.PainIntensity = MathF.Max(0f, pain.PainIntensity - PainDecay * deltaTime);
            if (!pain.HasInjuredBody) ResolveInjuredBody(e, ref pain);
        });

        Core.World.Query(in _rigQuery, (Entity e, ref ActiveRagdollRigComponent rig) =>
        {
            if (rig.Frequency == null) return;
            float hurt = 0f; ulong joints = 0UL;
            if (e.Has<PainStateComponent>())
            {
                var pain = e.Get<PainStateComponent>();
                hurt = pain.PainIntensity;
                joints = pain.InjuredJoints;
            }
            float rate = MathF.Min(1f, RecoveryRate * deltaTime);
            for (int j = 0; j < (int)ActiveRagdollJoint.Count; j++)
            {
                var joint = (ActiveRagdollJoint)j;
                float baseline = joint == ActiveRagdollJoint.Pelvis ? PelvisFrequency : BaseFrequency;
                float low = IsLeg(joint) ? LegHitFrequency : HitFrequency;
                float share = (joints & (1UL << j)) != 0 ? 1f : joint is ActiveRagdollJoint.Spine or ActiveRagdollJoint.Chest ? SpineCompliance : 0f;
                if (joint == ActiveRagdollJoint.Pelvis) share *= 0.5f;
                float target = baseline + (MathF.Min(low, baseline) - baseline) * Math.Clamp(hurt * share, 0f, 1f);
                ref float f = ref rig.Frequency[j];
                if (f <= 0f || target < f) f = target;
                else f += (target - f) * rate;
            }
        });
    }

    private void ResolveInjuredBody(Entity rig, ref PainStateComponent pain)
    {
        if (string.IsNullOrEmpty(pain.ClutchingPart)) return;
        if (!_ragdolls.TryGetDynamicBody(rig, pain.ClutchingPart, out var body, out _)) return;
        var pose = _bepu.GetPose(body);
        pain.InjuredBody = body;
        pain.LocalHitPoint = Vector3.Transform((pain.WorldHitPoint - pose.Position).ToFloat(), Quaternion.Inverse(pose.Orientation));
        pain.HasInjuredBody = true;
    }

    private static bool IsLeg(ActiveRagdollJoint joint) => joint is ActiveRagdollJoint.HipL or ActiveRagdollJoint.KneeL or ActiveRagdollJoint.AnkleL
        or ActiveRagdollJoint.HipR or ActiveRagdollJoint.KneeR or ActiveRagdollJoint.AnkleR;

    /// <summary>The joint a bone hangs off and its parents up to the pelvis, as a bit mask of <see cref="ActiveRagdollJoint"/>.</summary>
    public static ulong JointsFrom(string bone)
    {
        int j = RagdollSystem.ActiveJointOf(bone);
        // Bones the balance doesn't drive (fingers, toes, the jaw): the nearest that it does.
        if (j < 0)
        {
            if (bone.StartsWith("jaw", StringComparison.Ordinal)) j = (int)ActiveRagdollJoint.Head;
            else if (bone.EndsWith(".L", StringComparison.Ordinal)) j = bone.StartsWith("toe", StringComparison.Ordinal) ? (int)ActiveRagdollJoint.AnkleL : (int)ActiveRagdollJoint.WristL;
            else if (bone.EndsWith(".R", StringComparison.Ordinal)) j = bone.StartsWith("toe", StringComparison.Ordinal) ? (int)ActiveRagdollJoint.AnkleR : (int)ActiveRagdollJoint.WristR;
            else return 0UL;
        }
        ulong mask = 0UL;
        for (int guard = 0; j >= 0 && guard < 8; guard++)
        {
            mask |= 1UL << j;
            j = ParentOf((ActiveRagdollJoint)j);
        }
        return mask;
    }

    private static int ParentOf(ActiveRagdollJoint joint) => joint switch
    {
        ActiveRagdollJoint.Spine => (int)ActiveRagdollJoint.Pelvis,
        ActiveRagdollJoint.Chest => (int)ActiveRagdollJoint.Spine,
        ActiveRagdollJoint.Neck => (int)ActiveRagdollJoint.Chest,
        ActiveRagdollJoint.Head => (int)ActiveRagdollJoint.Neck,
        ActiveRagdollJoint.ShoulderL or ActiveRagdollJoint.ShoulderR => (int)ActiveRagdollJoint.Chest,
        ActiveRagdollJoint.ElbowL => (int)ActiveRagdollJoint.ShoulderL,
        ActiveRagdollJoint.ElbowR => (int)ActiveRagdollJoint.ShoulderR,
        ActiveRagdollJoint.WristL => (int)ActiveRagdollJoint.ElbowL,
        ActiveRagdollJoint.WristR => (int)ActiveRagdollJoint.ElbowR,
        ActiveRagdollJoint.HipL or ActiveRagdollJoint.HipR => (int)ActiveRagdollJoint.Pelvis,
        ActiveRagdollJoint.KneeL => (int)ActiveRagdollJoint.HipL,
        ActiveRagdollJoint.KneeR => (int)ActiveRagdollJoint.HipR,
        ActiveRagdollJoint.AnkleL => (int)ActiveRagdollJoint.KneeL,
        ActiveRagdollJoint.AnkleR => (int)ActiveRagdollJoint.KneeR,
        _ => -1
    };
}
