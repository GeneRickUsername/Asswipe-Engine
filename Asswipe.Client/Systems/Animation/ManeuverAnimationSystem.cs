using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Prototypes.Animation;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Poses the crouch spring and the evasive maneuvers (<see cref="Maneuver"/>) that
/// <see cref="Asswipe.Shared.Movement.CombatMovementSystem"/> drives, as an Overlay layer on top of locomotion:
///
/// <list type="bullet">
/// <item><b>Crouch</b>: the <c>Crouch_Low</c> pose at <see cref="CombatMovementComponent.Crouch"/>, which is a spring, so
/// a fast crouch dips past the pose and settles instead of snapping, and a landing compresses the knees.</item>
/// <item><b>Dodge leaps</b> (Q/E): <c>Leap_Tuck</c>, knees up, eased in at the take-off and out before the landing.</item>
/// <item><b>Quick duck</b> (F): <c>Duck_Quick</c> under the crouch, dipping and coming back up on the maneuver's clock.</item>
/// <item><b>Back roll</b> (backstep crouched): <c>Roll_Tuck</c> plus a full backward turn of the whole body about the hips.</item>
/// <item><b>Handstand</b> (backstep standing): <c>Handstand</c> plus a backward turn through the inverted pose and back
/// onto the feet, lifted on an arc.</item>
/// </list>
///
/// <para>The body is kept on the ground by foot planting: after the pose is blended, the root bone is lowered so the
/// lower foot sits at its rest height, which is what makes a deep crouch bend the knees instead of sinking the model.
/// At the IkOverrides stage the limbs' FABRIK targets are moved onto the posed limbs, so the solver follows the maneuver
/// rather than the walk cycle's targets.</para>
///
/// Poses are cached <see cref="PosePrototype"/> assets (<c>Assets/Prototypes/Poses</c>), fetched through the event's pose
/// cache, so they can be re-authored in the Animation Editor.
/// </summary>
public sealed partial class ManeuverAnimationSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public const string CrouchPose = "Crouch_Low";
    public const string LeapPose = "Leap_Tuck";
    public const string DuckPose = "Duck_Quick";
    public const string RollPose = "Roll_Tuck";
    public const string HandstandPose = "Handstand";

    /// <summary>Before AnimationEvaluationSystem (Main / -50), so the frame's debug values are cleared first.</summary>
    public override int Order => -100;

    /// <summary>Clears the debug values; the pose layer fills them in again while the rigs are evaluated.</summary>
    public override void Update(float deltaTime)
    {
        LastRootDrop = 0f;
        LastBodyAngle = 0f;
    }

    /// <summary>Feet are planted while grounded and not mid-air maneuver (set false to see the raw pose).</summary>
    public bool PlantFeet = true;
    /// <summary>Last frame's root drop in metres (tests, debug).</summary>
    public float LastRootDrop { get; private set; }
    /// <summary>Last frame's whole-body turn in degrees (tests, debug).</summary>
    public float LastBodyAngle { get; private set; }

    private readonly Dictionary<string, Entity> _bones = new(StringComparer.Ordinal);
    private static readonly string[] Effectors = { "foot.L", "foot.R", "hand.L", "hand.R" };

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        Entity rig = ev.RootEntity;
        if (!rig.Has<CombatMovementComponent>()) return;
        ref var move = ref rig.Get<CombatMovementComponent>();

        switch (ev.Stage)
        {
            case PoseEvaluationStage.Overlay: Pose(rig, ref move, ev); break;
            case PoseEvaluationStage.IkOverrides: PlaceTargets(rig, in move, ev); break;
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // Pose
    // ---------------------------------------------------------------------------------------------------------

    private void Pose(Entity rig, ref CombatMovementComponent move, in PoseEvaluationEvent ev)
    {
        float crouch = Math.Clamp(move.Crouch, 0f, 1.3f);
        var kind = move.Maneuver;
        float p = move.ManeuverProgress;

        if (crouch <= 0.001f && kind == Maneuver.None) return;
        float angle = 0f;        // whole-body turn this frame, degrees (backward is negative)

        if (crouch > 0.001f && ev.Poses.TryGet(CrouchPose, out var crouchPose))
            PoseMath.BlendPoseIntoWorking(ev.WorkingBones, crouchPose, crouch);

        switch (kind)
        {
            case Maneuver.LeapLeft or Maneuver.LeapRight:
                // In and out with the jump, strongest around the apex.
                if (ev.Poses.TryGet(LeapPose, out var leap))
                    PoseMath.BlendPoseIntoWorking(ev.WorkingBones, leap, Ramp(p, 0.18f, 0.75f));
                break;

            case Maneuver.QuickDuck:
                if (ev.Poses.TryGet(DuckPose, out var duck))
                    PoseMath.BlendPoseIntoWorking(ev.WorkingBones, duck, Bump(p));
                break;

            case Maneuver.BackRoll:
                if (ev.Poses.TryGet(RollPose, out var roll))
                    PoseMath.BlendPoseIntoWorking(ev.WorkingBones, roll, Ramp(p, 0.12f, 0.8f));
                // One full backward turn about the hips: the ball of the body rolls over its back.
                angle = -360f * Spin(p);
                break;

            case Maneuver.Handstand:
                if (ev.Poses.TryGet(HandstandPose, out var hand))
                    PoseMath.BlendPoseIntoWorking(ev.WorkingBones, hand, Ramp(p, 0.15f, 0.7f));
                // Backward through the handstand (inverted around the middle) and back onto the feet.
                angle = -360f * Spin(p);
                break;
        }

        var rootBone = RootBone(rig);
        if (rootBone == Entity.Null) return;

        if (angle != 0f)
        {
            LastBodyAngle = angle;
            // Turn the whole body about the character's left axis, pivoting around the hips, and lift it on an arc so the
            // head clears the ground at the half-way point.
            float lift = kind == Maneuver.Handstand ? move.HandstandHeight : 0.12f;
            Vector3 pivot = new(0f, HipHeight(rig, ev.WorkingBones), 0f);
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle * (MathF.PI / 180f));
            RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, rotation, pivot, new Vector3(0f, MathF.Sin(MathF.PI * p) * lift, 0f));
            return; // the body is off its feet; planting them would fight the turn
        }

        if (!PlantFeet || !move.Grounded) return;

        // Foot planting: drop the root until the lower foot is back at its rest height, so a crouch bends the knees
        // instead of lowering the model through the floor (and the spring's overshoot is a real dip).
        float posed = LowestFoot(rig, ev, out float rest);
        float drop = posed - rest;
        if (MathF.Abs(drop) > 0.0005f && float.IsFinite(drop))
        {
            LastRootDrop = -drop;
            RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, Quaternion.Identity, Vector3.Zero, new Vector3(0f, -drop, 0f));
        }
    }

    /// <summary>0 -> 1 -> 0 over the maneuver, flat through the middle (in over <paramref name="inFrac"/>, out after <paramref name="outFrac"/>).</summary>
    public static float Ramp(float p, float inFrac, float outFrac)
    {
        p = Math.Clamp(p, 0f, 1f);
        float w = p < inFrac ? p / MathF.Max(1e-3f, inFrac)
                : p > outFrac ? 1f - (p - outFrac) / MathF.Max(1e-3f, 1f - outFrac)
                : 1f;
        return Smooth(Math.Clamp(w, 0f, 1f));
    }

    /// <summary>A single smooth bump: 0 at the ends, 1 in the middle.</summary>
    public static float Bump(float p) => Smooth(MathF.Sin(MathF.PI * Math.Clamp(p, 0f, 1f)));

    /// <summary>Turn fraction over a maneuver: slow out of the start, fast through the middle, slow into the landing.</summary>
    public static float Spin(float p)
    {
        p = Math.Clamp(p, 0f, 1f);
        return p * p * (3f - 2f * p);
    }

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    // ---------------------------------------------------------------------------------------------------------
    // IK targets
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// While a maneuver or a deep crouch is on, the limbs follow the pose: each chain's target is moved onto the posed
    /// effector, so FABRIK keeps the pose instead of pulling the limbs back to the gait's targets.
    /// </summary>
    private void PlaceTargets(Entity rig, in CombatMovementComponent move, in PoseEvaluationEvent ev)
    {
        if (move.Maneuver == Maneuver.None && move.Crouch <= 0.05f) return;
        if (!rig.Has<FabrikChainSourceComponent>()) return;
        var chains = rig.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;

        var bones = Bones(rig);
        for (int i = 0; i < chains.Count; i++)
        {
            string name = chains[i].EndEffectorBone;
            if (Array.IndexOf(Effectors, name) < 0 || !bones.TryGetValue(name, out Entity bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            Vector3 local = RigPoseMath.CharPosition(rig, bone, ev.WorkingBones);
            if (!float.IsFinite(local.X) || !float.IsFinite(local.Y) || !float.IsFinite(local.Z)) continue;
            var spec = chains[i];
            spec.TargetPosition = RigPoseMath.ToWorld(rig, local);
            chains[i] = spec;
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // Rig lookups
    // ---------------------------------------------------------------------------------------------------------

    private Dictionary<string, Entity> Bones(Entity rig)
    {
        _bones.Clear();
        SkeletonHierarchy.BuildBoneNameMap(rig, _bones);
        return _bones;
    }

    /// <summary>The rig's root bone (the hips' top-most bone parent under the rig).</summary>
    private Entity RootBone(Entity rig)
    {
        if (rig.Has<Asswipe.Shared.Components.Bones.SkeletonComponent>())
        {
            Entity root = rig.Get<Asswipe.Shared.Components.Bones.SkeletonComponent>().RootBone;
            if (SkeletonHierarchy.IsAlive(root) && root.Has<Asswipe.Shared.Components.Bones.BoneComponent>()) return root;
        }
        return Bones(rig).TryGetValue("hips", out var hips) ? hips : Entity.Null;
    }

    private float HipHeight(Entity rig, Dictionary<string, BonePoseSample> working) =>
        Bones(rig).TryGetValue("hips", out var hips) ? MathF.Max(0.2f, RigPoseMath.CharPosition(rig, hips, working).Y) : 0.9f;

    /// <summary>Character-space height of the lower foot in the posed pose, and in the rig's rest pose (cached).</summary>
    private float LowestFoot(Entity rig, in PoseEvaluationEvent ev, out float restHeight)
    {
        var bones = Bones(rig);
        float posed = float.MaxValue;
        foreach (string name in Feet)
        {
            if (!bones.TryGetValue(name, out Entity bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            posed = MathF.Min(posed, RigPoseMath.CharPosition(rig, bone, ev.WorkingBones).Y);
        }
        restHeight = RestFootHeight(rig, ev);
        return posed == float.MaxValue ? restHeight : posed;
    }

    private static readonly string[] Feet = { "foot.L", "foot.R" };
    private readonly Dictionary<Entity, float> _restFoot = new();
    private readonly Dictionary<string, BonePoseSample> _restWorking = new(StringComparer.Ordinal);

    /// <summary>The lower foot's height in the rest pose, in metres above the rig root (same for every rig of a shape).</summary>
    private float RestFootHeight(Entity rig, in PoseEvaluationEvent ev)
    {
        if (_restFoot.TryGetValue(rig, out float cached)) return cached;

        PoseMath.CopyInto(_restWorking, ev.RestPose);
        var bones = Bones(rig);
        float height = float.MaxValue;
        foreach (string name in Feet)
            if (bones.TryGetValue(name, out Entity bone) && SkeletonHierarchy.IsAlive(bone))
                height = MathF.Min(height, RigPoseMath.CharPosition(rig, bone, _restWorking).Y);

        if (height == float.MaxValue) height = 0f;
        _restFoot[rig] = height;
        return height;
    }
}
