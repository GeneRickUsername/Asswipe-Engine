using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Movement;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Upper-body aim: the spine, chest and neck turn toward the character's <see cref="AimComponent"/> look on top of
/// whatever the body is doing (OverlayAdditive stage). In free roam (tank mode) this is the twist the body makes before its feet
/// catch up: once the look is past <see cref="CombatMovementComponent.TurnInPlaceThreshold"/> the body turns and the
/// feet step round (<see cref="TurnStepAnimationSystem"/>). On a lane (side view) the body faces whichever way along the
/// track the cursor is and this bends the chest and head up or down toward it. Fades out for maneuvers, and over the
/// shoulder when not locked to the aim, once the camera swings more than <see cref="UnlockedCutoff"/> off the path of movement.
/// </summary>
public sealed partial class LookAnimationSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>Largest yaw the upper body takes up (degrees); the body turns for the rest.</summary>
    public float MaxYaw = 70f;
    /// <summary>Largest pitch the chest and head take up (degrees).</summary>
    public float MaxPitch = 55f;
    /// <summary>How fast the twist follows the look (1/s).</summary>
    public float Response = 14f;
    /// <summary>
    /// Over the shoulder and not locked to the aim (<see cref="CombatStance.IsLocked"/>): once the camera is more than this
    /// many degrees off the path of movement (or the body's facing when standing), the upper body and head stop following
    /// it and ease back to the body, so they don't over-twist toward a camera swung round to look back or across.
    /// </summary>
    public float UnlockedCutoff = 120f;
    /// <summary>Degrees before <see cref="UnlockedCutoff"/> over which the look fades out.</summary>
    public float CutoffFade = 30f;

    /// <summary>Last cutoff weight for a rig (1 = following the camera, 0 = let go; tests, debug).</summary>
    public float LastCutoff(Entity rig) => _cutoff.TryGetValue(rig, out var c) ? c : 1f;
    private readonly Dictionary<Entity, float> _cutoff = new();

    // Share of the twist per bone: spine, chest, neck.
    private static readonly (string Bone, float Yaw, float Pitch)[] Chain = { ("spine", 0.25f, 0.2f), ("chest", 0.4f, 0.35f), ("neck", 0.35f, 0.45f) };

    private readonly Dictionary<Entity, (float Yaw, float Pitch, float Weight)> _state = new();
    private readonly Dictionary<string, Entity> _bones = new(StringComparer.Ordinal);

    /// <summary>Last applied twist for a rig (degrees; tests, debug).</summary>
    public (float Yaw, float Pitch) LastTwist(Entity rig) =>
        _state.TryGetValue(rig, out var s) ? (s.Yaw * s.Weight * 180f / MathF.PI, s.Pitch * s.Weight * 180f / MathF.PI) : (0f, 0f);

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.OverlayAdditive) return;
        Entity rig = ev.RootEntity;
        if (rig.Has<Asswipe.Shared.Components.AI.AiComponent>() && rig.Has<CombatMovementComponent>()) { PoseAiLook(rig, ev); return; }
        if (!rig.Has<AimComponent>() || !rig.Has<CombatMovementComponent>()) return;
        var aim = rig.Get<AimComponent>();
        var move = rig.Get<CombatMovementComponent>();
        // A nearby character (TargetAwarenessSystem) overrides the camera: the spine, chest and neck turn to them.
        bool targeted = move.HasLookTarget;
        if (!targeted && (!aim.Initialized || (move.PlayerControlled && !move.FollowLook))) { _state.Remove(rig); return; }
        // A roll or flip turns the whole body; a look still fading out would twist the turned spine into the floor.
        if (move.IsRolling) { _state.Remove(rig); return; }

        const float deg = MathF.PI / 180f;
        float aimYaw = aim.Yaw, aimPitch = aim.Pitch;
        Vector3 bodyUp = Vector3.Transform(Vector3.UnitY, rig.Has<Asswipe.Shared.Components.TransformComponent>() ? rig.Get<Asswipe.Shared.Components.TransformComponent>().Rotation : Quaternion.Identity);
        if (targeted && TargetDirection(rig, move, out var toTarget))
        {
            aimYaw = CombatMovementSystem.YawOf(bodyUp, toTarget);
            aimPitch = MathF.Asin(Math.Clamp(Vector3.Dot(toTarget, bodyUp), -1f, 1f));
        }
        else if (targeted && (!aim.Initialized || (move.PlayerControlled && !move.FollowLook))) { _state.Remove(rig); return; }
        else targeted = false;
        float yaw = Math.Clamp(LaneMath.WrapAngle(aimYaw - move.Yaw), -MaxYaw * deg, MaxYaw * deg);
        float pitch = Math.Clamp(aimPitch, -MaxPitch * deg, MaxPitch * deg);
        float weight = move.Maneuver == Maneuver.None ? 1f : 0f;
        float cutoff = 1f;
        if (!targeted && move.CameraRelativeMove && move.InFreeZone && !CombatStance.IsLocked(rig))
        {
            // Off the path: measure the camera against where the character is going (or facing, when it stands).
            Vector3 up = Vector3.Transform(Vector3.UnitY, rig.Has<Asswipe.Shared.Components.TransformComponent>() ? rig.Get<Asswipe.Shared.Components.TransformComponent>().Rotation : Quaternion.Identity);
            Vector3 hv = move.Velocity - up * Vector3.Dot(move.Velocity, up);
            float pathYaw = hv.LengthSquared() > 0.25f ? CombatMovementSystem.YawOf(up, Vector3.Normalize(hv)) : move.Yaw;
            float off = MathF.Abs(LaneMath.WrapAngle(aim.Yaw - pathYaw)) / deg;
            float t = Math.Clamp((UnlockedCutoff - off) / MathF.Max(1f, CutoffFade), 0f, 1f);
            cutoff = t * t * (3f - 2f * t);
        }
        _cutoff[rig] = cutoff;
        weight *= cutoff;

        float k = 1f - MathF.Exp(-Response * MathF.Max(0f, ev.DeltaTime));
        (float Yaw, float Pitch, float Weight) s = _state.TryGetValue(rig, out var prev) ? prev : (yaw, pitch, weight);
        s = (s.Yaw + (yaw - s.Yaw) * k, s.Pitch + (pitch - s.Pitch) * k, s.Weight + (weight - s.Weight) * k);
        _state[rig] = s;
        if (s.Weight < 0.01f || (MathF.Abs(s.Yaw) < 1e-3f && MathF.Abs(s.Pitch) < 1e-3f)) return;

        _bones.Clear();
        SkeletonHierarchy.BuildBoneNameMap(rig, _bones);
        foreach (var (name, yawShare, pitchShare) in Chain)
        {
            if (!_bones.TryGetValue(name, out var bone)) continue;
            // Character space: +Y up (a positive yaw turns forward toward the character's left, like AimComponent.Yaw),
            // +X left (a negative turn about it tips forward up, so the look rises).
            var rot = Quaternion.Concatenate(
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, -s.Pitch * pitchShare * s.Weight),
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, s.Yaw * yawShare * s.Weight));
            RigPoseMath.RotateBoneInCharSpace(rig, bone, ev.WorkingBones, rot);
        }
    }

    /// <summary>Largest yaw an AI's look takes up with the head (degrees); the torso takes half of it.</summary>
    public float AiMaxYaw = 110f;

    // An AI's look: the head ends up looking along it, the torso (spine + chest) turns halfway between the pelvis and the head.
    private static readonly (string Bone, float Share)[] AiChain = { ("spine", 0.2f), ("chest", 0.3f), ("neck", 0.25f), ("head", 0.25f) };

    /// <summary>
    /// A brain's look (<see cref="Asswipe.Shared.Components.AI.AiComponent.Look"/>): the head turns to it and the torso
    /// half as far, so the body stays where it stands while the fighter looks round, and when it turns to someone, the
    /// head leads and the chest follows.
    /// </summary>
    private void PoseAiLook(Entity rig, in PoseEvaluationEvent ev)
    {
        var ai = rig.Get<Asswipe.Shared.Components.AI.AiComponent>();
        var move = rig.Get<CombatMovementComponent>();
        if (move.IsRolling || ai.Look.LengthSquared() < 1e-6f) { _state.Remove(rig); return; }
        const float deg = MathF.PI / 180f;
        Vector3 up = Vector3.Transform(Vector3.UnitY, rig.Has<Asswipe.Shared.Components.TransformComponent>() ? rig.Get<Asswipe.Shared.Components.TransformComponent>().Rotation : Quaternion.Identity);
        Vector3 flat = ai.Look - up * Vector3.Dot(ai.Look, up);
        if (flat.LengthSquared() < 1e-6f) return;
        float yaw = Math.Clamp(LaneMath.WrapAngle(CombatMovementSystem.YawOf(up, Vector3.Normalize(flat)) - move.Yaw), -AiMaxYaw * deg, AiMaxYaw * deg);
        float pitch = 0f;
        if (ai.Target != Entity.Null && SkeletonHierarchy.IsAlive(ai.Target) && ai.Target.Has<Asswipe.Shared.Components.TransformComponent>())
        {
            // Look at its head height, not its feet.
            var me = rig.Get<Asswipe.Shared.Components.TransformComponent>().Position;
            var them = ai.Target.Get<Asswipe.Shared.Components.TransformComponent>().Position;
            Vector3 d = new((float)(them.X - me.X), (float)(them.Y - me.Y), (float)(them.Z - me.Z));
            float h = Vector3.Dot(d, up), r = (d - up * h).Length();
            if (r > 0.3f) pitch = Math.Clamp(MathF.Atan2(h, r), -MaxPitch * deg, MaxPitch * deg);
        }
        float weight = move.Maneuver == Maneuver.None ? 1f : 0f;
        float k = 1f - MathF.Exp(-Response * 0.6f * MathF.Max(0f, ev.DeltaTime));
        (float Yaw, float Pitch, float Weight) s = _state.TryGetValue(rig, out var prev) ? prev : (yaw, pitch, weight);
        s = (s.Yaw + (yaw - s.Yaw) * k, s.Pitch + (pitch - s.Pitch) * k, s.Weight + (weight - s.Weight) * k);
        _state[rig] = s;
        if (s.Weight < 0.01f || (MathF.Abs(s.Yaw) < 1e-3f && MathF.Abs(s.Pitch) < 1e-3f)) return;
        _bones.Clear();
        SkeletonHierarchy.BuildBoneNameMap(rig, _bones);
        foreach (var (name, share) in AiChain)
        {
            if (!_bones.TryGetValue(name, out var bone)) continue;
            bool head = name is "neck" or "head";
            var rot = Quaternion.Concatenate(
                Quaternion.CreateFromAxisAngle(Vector3.UnitX, -s.Pitch * (head ? 0.4f : 0.1f) * s.Weight),
                Quaternion.CreateFromAxisAngle(Vector3.UnitY, s.Yaw * share * s.Weight));
            RigPoseMath.RotateBoneInCharSpace(rig, bone, ev.WorkingBones, rot);
        }
    }

    /// <summary>The unit direction from the character's neck to its look target's head, world space.</summary>
    private bool TargetDirection(Entity rig, in CombatMovementComponent move, out Vector3 dir)
    {
        dir = default;
        _bones.Clear();
        SkeletonHierarchy.BuildBoneNameMap(rig, _bones);
        if (!_bones.TryGetValue("neck", out var neck)) return false;
        var m = SkeletonHierarchy.ComputeWorldMatrix(neck);
        Vector3 d = new((float)(move.LookTarget.X - m.M41), (float)(move.LookTarget.Y - m.M42), (float)(move.LookTarget.Z - m.M43));
        if (d.LengthSquared() < 1e-4f || !float.IsFinite(d.X + d.Y + d.Z)) return false;
        dir = Vector3.Normalize(d);
        return true;
    }
}
