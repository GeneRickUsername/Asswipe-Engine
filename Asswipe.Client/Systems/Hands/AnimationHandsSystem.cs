using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Audio;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Hands;

public sealed class AnimationHandsSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;

    private const float BoreEnd = 0.62f;

    private readonly Dictionary<Entity, DrawPhysics.DrawSpringState> _springs = new();
    private readonly Dictionary<Entity, bool> _whipStarted = new();

    [Event]
    public void OnPose(ref PoseEvaluationEvent ev)
    {
        var e = ev.RootEntity;
        if (!HandReachSystem.Busy(e))
        {
            if (ev.Stage == PoseEvaluationStage.IkPriority && _springs.TryGetValue(e, out var settle) && settle.Active)
                StepPostDrawSettle(e, ref settle, ev.DeltaTime);
            return;
        }
        var reach = e.Get<HandReachComponent>();
        if (reach.SwitchingHands) return;
        var cfg = HandReachSystem.Config(e);
        float t = reach.Progress;
        bool isBeltReach = reach.Source is { Action: PickupAction.Grab, Slot: not null };
        float weight = isBeltReach ? DrawPhysics.FastReach(t) : t * t * (3f - 2f * t);
        var up = Asswipe.Shared.Systems.Movement.CombatMovementSystem.UpOf(e);

        if (reach.Source == null && ev.Stage == PoseEvaluationStage.OverlayPose && ev.WorkingBones.TryGetValue(cfg.Hips, out var hips))
        {
            // Convert the vertical offset in metres into the hips parent's local units.
            var map = SkeletonHierarchy.BoneMap(e);
            if (!map.TryGetValue(cfg.Hips, out var bone) || !SkeletonHierarchy.TryGetParent(bone, out var parent)) return;
            var m = SkeletonHierarchy.ComputeWorldMatrix(parent);
            if (!Matrix4X4.Invert(m, out var inverse)) return;
            float height = (float)Vector3D.Dot(reach.Target - e.Get<TransformComponent>().Position, up.ToDouble());
            float crouch = Math.Clamp(cfg.Crouch - height, 0f, cfg.Crouch);
            var down = Vector3D.TransformNormal((up * (-crouch * weight)).ToDouble(), inverse);
            hips.Position += down.ToFloat();
            ev.WorkingBones[cfg.Hips] = hips;
        }
        if (ev.Stage != PoseEvaluationStage.IkPriority || !e.Has<FabrikChainSourceComponent>()) return;
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;

        var frame = PoseAuthoring.GetRigFrame(e);
        var invRig = Quaternion.Inverse(frame.Rotation);

        foreach (var hand in reach.Grips!)
        {
            if (!HandsSystem.Valid(hand) || !hand.Has<BoneComponent>()) continue;
            var name = hand.Get<BoneComponent>().BoneName;
            for (int i = 0; i < chains.Count; i++)
            {
                var spec = chains[i];
                if (spec.EndEffectorBone != name) continue;
                // A held gun blends its actual grip to this target in FirearmViewSystem.
                if (e.Has<Asswipe.Shared.Components.Weapons.FirearmComponent>() &&
                    e.Get<Asswipe.Shared.Components.Weapons.FirearmComponent>().Drawn &&
                    HandsSystem.Held(hand) == new WeaponView(e).Held &&
                    HandsSystem.Held(hand) != Entity.Null) continue;

                if (!HolsterSystem.TryHandSocket(e, name, out var fromPos, out var fromRot))
                {
                    fromPos = SkeletonHierarchy.ComputeWorldMatrix(hand).GetTranslation();
                    fromRot = Asswipe.Systems.IK.FABRIKSolverSystem.ComputeWorldRotation(hand);
                }

                if (reach.DrawingOut)
                {
                    ApplyDrawingOut(e, ref spec, name, in reach, in frame, invRig, fromPos, fromRot, ev.DeltaTime);
                }
                else
                {
                    _whipStarted.Remove(e);
                    var target = reach.Target + (up * (reach.Dropping ? cfg.DropHeight : 0f)).ToDouble();
                    // Sweep around the torso in cylindrical coordinates so reaching to a hip/belt never clips through the ribcage.
                    Vector3 fromLocal = Vector3.Transform((fromPos - frame.Origin).ToFloat(), invRig);
                    Vector3 toLocal = Vector3.Transform((target - frame.Origin).ToFloat(), invRig);
                    Vector3 sweptLocal = DrawPhysics.BlendAroundTorso(fromLocal, toLocal, weight);
                    // For loose floor/table grabs, lift cleanly above the resting surface before descending onto the grip
                    // so the hand never phases horizontally through tables, consoles, or the ground.
                    if (reach.Source == null && !reach.Dropping)
                    {
                        float clearance = MathF.Sin(weight * MathF.PI) * 0.095f;
                        sweptLocal.Y += clearance;
                    }
                    spec.TargetPosition = frame.ToWorld(sweptLocal);
                    // Anatomical outward elbow pole so the arm bends naturally outside the ribcage during reach.
                    bool isLeft = name.EndsWith(".L", StringComparison.Ordinal);
                    float side = isLeft ? 1f : -1f;
                    spec.PolePosition = frame.ToWorld(new Vector3(side * 0.46f, 1.02f, 0.06f));
                    spec.HasPole = true;
                    if (reach.HasTargetRotation && spec.HasEffectorSocket)
                    {
                        spec.TargetRotation = Quaternion.Slerp(fromRot, Quaternion.Normalize(reach.TargetRotation), weight);
                        spec.HasTargetRotation = true;
                        spec.TargetIsSocket = true;
                    }
                    else
                    {
                        spec.HasTargetRotation = false;
                        spec.TargetIsSocket = false;
                    }
                    spec.Claimed = true;
                }
                chains[i] = spec;
            }
        }

        // Off-hand scabbard steadying: while drawing a blade, if the other hand is free, sweep it around the front
        // of the waist to hold and counter-steady the scabbard mouth!
        if (reach.DrawingOut && reach.DrawIsBlade)
        {
            float tDraw = Math.Clamp(reach.Progress, 0f, 1f);
            float steadyWeight = tDraw < BoreEnd
                ? DrawPhysics.FastReach(Math.Clamp(tDraw / 0.25f, 0f, 1f))
                : 1f - DrawPhysics.FastReach(Math.Clamp((tDraw - BoreEnd) / (1f - BoreEnd), 0f, 1f));
            if (steadyWeight > 0.02f)
            {
                string primaryBone = reach.Grips![0].Has<BoneComponent>() ? reach.Grips[0].Get<BoneComponent>().BoneName : "hand.R";
                string offBone = primaryBone == "hand.R" ? "hand.L" : "hand.R";
                var offHand = HandsSystem.All(e).FirstOrDefault(h => h.Has<BoneComponent>() && h.Get<BoneComponent>().BoneName == offBone);
                if (offHand != Entity.Null && HandsSystem.Free(offHand))
                {
                    for (int i = 0; i < chains.Count; i++)
                    {
                        var offSpec = chains[i];
                        if (offSpec.EndEffectorBone != offBone || offSpec.Claimed) continue;
                        if (!HolsterSystem.TryHandSocket(e, offBone, out var offFromWorld, out _))
                            offFromWorld = SkeletonHierarchy.ComputeWorldMatrix(offHand).GetTranslation();
                        Vector3 offFromLocal = Vector3.Transform((offFromWorld - frame.Origin).ToFloat(), invRig);
                        float s = DrawPhysics.BoreProgress(Math.Clamp(tDraw / BoreEnd, 0f, 1f));
                        Vector3 scabbardMouthLocal = DrawPhysics.ScabbardSteadyHandLocal(reach.DrawLocalOrigin, reach.DrawLocalAxis, s);
                        Vector3 offPosLocal = DrawPhysics.BlendAroundTorso(offFromLocal, scabbardMouthLocal, steadyWeight);
                        offSpec.TargetPosition = frame.ToWorld(offPosLocal);
                        offSpec.HasTargetRotation = false;
                        offSpec.TargetIsSocket = false;
                        offSpec.Claimed = true;
                        chains[i] = offSpec;
                        break;
                    }
                }
            }
        }
    }

    private void ApplyDrawingOut(
        Entity e,
        ref FabrikChainSpec spec,
        string handBone,
        in HandReachComponent reach,
        in PoseAuthoring.RigFrame frame,
        Quaternion invRig,
        Vector3D<double> readyWorldPos,
        Quaternion readyWorldRot,
        float dt)
    {
        float t = Math.Clamp(reach.Progress, 0f, 1f);
        bool socket = spec.HasEffectorSocket;

        if (t < BoreEnd)
        {
            _whipStarted[e] = false;
            float u = t / BoreEnd;
            float s = DrawPhysics.BoreProgress(u);

            DrawPhysics.ConstrainedBladeDrawPose(
                reach.DrawLocalOrigin,
                reach.DrawLocalRotation,
                reach.DrawLocalAxis,
                reach.DrawLength,
                s,
                reach.DrawIsBlade,
                out Vector3 localPos,
                out Quaternion localRot,
                out _);

            spec.TargetPosition = frame.ToWorld(localPos);
            spec.TargetRotation = Quaternion.Normalize(Quaternion.Concatenate(localRot, frame.Rotation));
            spec.HasTargetRotation = socket;
            spec.TargetIsSocket = socket;
            spec.Claimed = true;
            return;
        }

        // Tip has cleared the scabbard mouth: whip smoothly into ready using second-order spring physics.
        Vector3 readyLocalPos = Vector3.Transform((readyWorldPos - frame.Origin).ToFloat(), invRig);
        Quaternion readyLocalRot = Quaternion.Normalize(Quaternion.Concatenate(readyWorldRot, invRig));

        if (!_whipStarted.TryGetValue(e, out bool started) || !started)
        {
            _whipStarted[e] = true;
            Vector3 mouthLocalPos = reach.DrawLocalOrigin + reach.DrawLocalAxis * reach.DrawLength;
            Quaternion relief = reach.DrawIsBlade
                ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, -5f * MathF.PI / 180f)
                : Quaternion.Identity;
            Quaternion mouthLocalRot = Quaternion.Normalize(Quaternion.Concatenate(relief, reach.DrawLocalRotation));

            float boreDuration = MathF.Max(0.08f, reach.DrawDuration * BoreEnd);
            float exitSpeed = (reach.DrawLength * 1.55f / boreDuration) * 0.85f;
            Vector3 exitVel = reach.DrawLocalAxis * exitSpeed +
                (reach.DrawIsBlade ? new Vector3(-0.32f, 0.22f, 0.18f) : new Vector3(0f, 0.12f, 0.08f));
            Vector3 angKick = reach.DrawIsBlade ? new Vector3(-3.0f, 1.3f, 0.7f) : new Vector3(-1.0f, 0f, 0f);

            var spring = default(DrawPhysics.DrawSpringState);
            spring.BeginWhip(handBone, mouthLocalPos, mouthLocalRot, readyLocalRot, exitVel, angKick, reach.DrawMassKg);
            _springs[e] = spring;

            if (reach.DrawIsBlade) _sound.PlayOn(e, "Swing", 0.22f, 1.32f);
        }

        if (_springs.TryGetValue(e, out var st) && st.Active)
        {
            st.Step(dt, readyLocalPos, readyLocalRot, out var outLocalPos, out var outLocalRot);
            _springs[e] = st;
            spec.TargetPosition = frame.ToWorld(outLocalPos);
            spec.TargetRotation = Quaternion.Normalize(Quaternion.Concatenate(outLocalRot, frame.Rotation));
            spec.HasTargetRotation = socket;
            spec.TargetIsSocket = socket;
            spec.Claimed = true;
        }
    }

    private void StepPostDrawSettle(Entity e, ref DrawPhysics.DrawSpringState st, float dt)
    {
        // Yield immediately to any combat action, block, or swap so follow-through never delays player input.
        if (!SkeletonHierarchy.IsAlive(e) || !e.Has<FabrikChainSourceComponent>() ||
            (e.Has<CombatActionComponent>() && e.Get<CombatActionComponent>() is var a &&
             (a.Blocking || a.State is not CombatActionState.Idle)))
        {
            _springs.Remove(e);
            return;
        }
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null || string.IsNullOrEmpty(st.HandBone) ||
            !HolsterSystem.TryHandSocket(e, st.HandBone, out var readyWorldPos, out var readyWorldRot))
        {
            _springs.Remove(e);
            return;
        }

        var frame = PoseAuthoring.GetRigFrame(e);
        var invRig = Quaternion.Inverse(frame.Rotation);
        Vector3 readyLocalPos = Vector3.Transform((readyWorldPos - frame.Origin).ToFloat(), invRig);
        Quaternion readyLocalRot = Quaternion.Normalize(Quaternion.Concatenate(readyWorldRot, invRig));

        st.Step(dt, readyLocalPos, readyLocalRot, out var outLocalPos, out var outLocalRot);
        if (!st.Active)
        {
            _springs.Remove(e);
            return;
        }
        _springs[e] = st;

        for (int i = 0; i < chains.Count; i++)
        {
            var spec = chains[i];
            if (!string.Equals(spec.EndEffectorBone, st.HandBone, StringComparison.Ordinal) || spec.Claimed) continue;
            spec.TargetPosition = frame.ToWorld(outLocalPos);
            spec.TargetRotation = Quaternion.Normalize(Quaternion.Concatenate(outLocalRot, frame.Rotation));
            spec.HasTargetRotation = spec.HasEffectorSocket;
            spec.TargetIsSocket = spec.HasEffectorSocket;
            spec.Claimed = true;
            chains[i] = spec;
            break;
        }
    }
}
