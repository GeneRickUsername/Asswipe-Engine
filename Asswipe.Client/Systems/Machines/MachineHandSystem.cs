using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Hands;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// The operator's active hand: hovers over the panel where the cursor is, and takes hold of (and rides) the held control.
/// A hand that was left holding a control when the active hand was switched stays on it. Hands go to and from the panel
/// over <see cref="BlendSeconds"/>. Also puts the hands on a board bay's mount and board (<see cref="BayGripComponent"/>).
/// Runs at the IkPriority pose stage, called by <see cref="HolsterSystem"/> after the weapon hand layers.
/// </summary>
public sealed class MachineHandSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>How far the hand stays off the panel, and off a control it has not taken (m).</summary>
    public const float HoverPanel = 0.06f, HoverControl = 0.035f;

    /// <summary>How long a hand takes to its new place when the active hand is switched, or the panel taken or left (s).</summary>
    public const float BlendSeconds = 0.5f;

    private enum Job : byte { None, Panel, Hold, Bay }

    /// <summary>One hand on its way: where it set off from and where it is now (in the character's space), and how far along (0..1).</summary>
    private struct Arm
    {
        public Job Job;
        public Vector3 From, Now;
        public Quaternion FromTurn, NowTurn;
        public float Done;
    }

    /// <summary>The hand bones this puts somewhere, or is taking back.</summary>
    private readonly Dictionary<Entity, Dictionary<string, Arm>> _driving = new();
    private readonly List<(Entity Hand, string Bone, Job Job, Vector3D<double> Target, Quaternion Rotation, Vector3 ClearanceNormal)> _hands = new();

    public override void Update(float deltaTime)
    {
        foreach (var e in _driving.Keys)
            if (!SkeletonHierarchy.IsAlive(e)) _driving.Remove(e);
    }

    public void PoseRig(Entity e, float dt)
    {
        if (!e.Has<FabrikChainSourceComponent>()) return;
        _hands.Clear();
        AtPanel(e);
        AtBay(e);

        if (!_driving.TryGetValue(e, out var arms))
        {
            if (_hands.Count == 0) return;
            _driving[e] = arms = new(StringComparer.Ordinal);
        }
        foreach (var bone in arms.Keys.ToList())
            if (!_hands.Any(h => h.Bone == bone)) Place(e, arms, bone, Job.None, default, default, Vector3.UnitY, dt);

        foreach (var (hand, bone, job, wanted, rotation, clearanceNormal) in _hands)
        {
            var target = wanted;
            // Never past the arm: something far gets a straight arm toward it.
            if (TryArm(hand, out var shoulder, out float reach))
            {
                Vector3 to = (target - shoulder).ToFloat();
                if (to.Length() > reach) target = shoulder + (Vector3.Normalize(to) * reach).ToDouble();
            }
            Place(e, arms, bone, job, target, rotation, clearanceNormal, dt);
        }
        if (arms.Count == 0) _driving.Remove(e);
    }

    /// <summary>Moves a hand on toward its place with an anti-phasing clearance arc, or back to where the animation has it.</summary>
    private static void Place(Entity e, Dictionary<string, Arm> arms, string bone, Job job, Vector3D<double> target, Quaternion turn, Vector3 clearanceNormal, float dt)
    {
        var body = e.Get<TransformComponent>();
        var toBody = Quaternion.Inverse(body.Rotation);
        bool known = arms.TryGetValue(bone, out var arm);
        bool animated = Animated(e, bone, out var pose, out var poseTurn);
        if (job == Job.None) (target, turn) = (pose, poseTurn);
        if (!known) (arm.Now, arm.NowTurn) = (Vector3.Transform((pose - body.Position).ToFloat(), toBody), Quaternion.Concatenate(poseTurn, toBody));
        if (arm.Job != job)
        {
            // On the bay the hand rides what the mouse is swinging, so it is there at once.
            bool jump = !animated || job == Job.Bay || arm.Job == Job.Bay;
            (arm.Job, arm.From, arm.FromTurn, arm.Done) = (job, arm.Now, arm.NowTurn, jump ? 1f : 0f);
        }
        else arm.Done = MathF.Min(1f, arm.Done + dt / BlendSeconds);

        if (job == Job.None && arm.Done >= 1f)
        {
            arms.Remove(bone);
            Release(e, bone);
            return;
        }
        if (arm.Done < 1f)
        {
            float w = arm.Done * arm.Done * (3f - 2f * arm.Done);
            var from = body.Position + Vector3.Transform(arm.From, body.Rotation).ToDouble();
            // Arc outward along the panel normal so the hand clears the console frame & adjacent controls instead of phasing through!
            Vector3 arcN = clearanceNormal.LengthSquared() > 1e-4f ? Vector3.Normalize(clearanceNormal) : Vector3.UnitY;
            float lift = MathF.Sin(w * MathF.PI) * 0.085f;
            target = Vector3D.Lerp(from, target, (double)w) + (arcN * lift).ToDouble();
            turn = Quaternion.Slerp(Quaternion.Concatenate(arm.FromTurn, body.Rotation), turn, w);
        }
        (arm.Now, arm.NowTurn) = (Vector3.Transform((target - body.Position).ToFloat(), toBody), Quaternion.Concatenate(turn, toBody));
        arms[bone] = arm;
        SetHand(e, bone, target, turn);
    }

    /// <summary>Where a hand would be without this system: where another layer has put it this frame, else as animated.</summary>
    private static bool Animated(Entity e, string bone, out Vector3D<double> position, out Quaternion rotation)
    {
        if (e.Get<FabrikChainSourceComponent>().Chains is { } chains)
            foreach (var chain in chains)
                if (chain.Claimed && chain.HasTargetRotation && chain.TargetIsSocket == chain.HasEffectorSocket && chain.EndEffectorBone == bone)
                {
                    (position, rotation) = (chain.TargetPosition, chain.TargetRotation);
                    return true;
                }
        return HolsterSystem.TryHandSocket(e, bone, out position, out rotation);
    }

    private void Put(Entity hand, Job job, Vector3D<double> target, Quaternion rotation, Vector3 clearanceNormal)
    {
        if (HandsSystem.Valid(hand) && hand.Has<BoneComponent>())
            _hands.Add((hand, hand.Get<BoneComponent>().BoneName, job, target, rotation, clearanceNormal));
    }

    private void Put(Entity hand, Job job, Vector3D<double> target, Vector3 normal, Vector3 up) =>
        Put(hand, job, target, HolsterSystem.LookRotation(-normal, up), normal);

    /// <summary>
    /// Computes an anatomical grip position and wrist orientation tailored to the doodad kind (vertical stick wrap
    /// for joysticks, top-bar grip for levers, rim grip for steering wheels, fingertip standoff for buttons/dials)
    /// so hands rest on the exterior of handles instead of phasing into meshes.
    /// </summary>
    public static (Vector3D<double> Target, Quaternion Rotation) ControlGripPose(
        in TransformComponent machineTx,
        Entity controlEntity,
        bool isLeftHand,
        Vector3 panelNormal,
        Vector3 panelUp,
        bool hovering)
    {
        var c = controlEntity.Get<MachineControlComponent>();
        var handleWorld = MachineControlGeometry.ToWorld(in machineTx, MachineControlGeometry.LocalHandle(in c, c.Value));
        var pivotWorld = MachineControlGeometry.ToWorld(in machineTx, c.Pivot);
        Vector3 n = panelNormal.LengthSquared() > 1e-4f ? Vector3.Normalize(panelNormal) : Vector3.UnitZ;
        Vector3 u = panelUp.LengthSquared() > 1e-4f ? Vector3.Normalize(panelUp) : Vector3.UnitY;
        Vector3 panelLeft = Vector3.Cross(u, n);
        panelLeft = panelLeft.LengthSquared() > 1e-4f ? Vector3.Normalize(panelLeft) : Vector3.UnitX;
        Vector3 sideOut = isLeftHand ? panelLeft : -panelLeft;

        Vector3 stem = (handleWorld - pivotWorld).ToFloat();
        Vector3 shaft = stem.LengthSquared() > 1e-5f ? Vector3.Normalize(stem) : u;

        Vector3 standoff;
        Quaternion rot;
        if (controlEntity.Has<SteeringControlComponent>())
        {
            // Rim wrap: palm faces into the wheel rim, thumb follows the rim tangent
            standoff = n * 0.020f;
            rot = HolsterSystem.LookRotation(-n, shaft);
        }
        else if (c.Kind == ControlKind.Joystick)
        {
            // Vertical/tilted stick grip: hand wraps around the outside of the shaft, thumb aligned up along +shaft
            Vector3 approach = Vector3.Normalize(-n * 0.80f - sideOut * 0.55f);
            standoff = n * 0.016f + sideOut * 0.018f;
            rot = HolsterSystem.LookRotation(approach, shaft);
        }
        else if (c.Kind == ControlKind.Lever)
        {
            // Overhand throttle/lever grip: palm rests on top of the handle knob aligned with the lever sweep plane
            Vector3 approach = Vector3.Normalize(-n * 0.78f - shaft * 0.45f);
            Vector3 gripUp = Vector3.Normalize(shaft * 0.85f + n * 0.35f);
            standoff = n * 0.016f + shaft * 0.010f;
            rot = HolsterSystem.LookRotation(approach, gripUp);
        }
        else
        {
            // Buttons, switches, rotaries: fingertip pinch standoff so the palm never sinks into the panel faceplate
            standoff = n * 0.024f;
            rot = HolsterSystem.LookRotation(-n, u);
        }

        if (hovering) standoff += n * HoverControl;
        return (handleWorld + standoff.ToDouble(), rot);
    }

    private void AtPanel(Entity e)
    {
        var machine = MachineInteraction.Operating(Core.World, e);
        if (machine == Entity.Null || !machine.IsAlive() || !machine.Has<MachineComponent>()) return;
        var t = machine.Get<TransformComponent>();
        var m = machine.Get<MachineComponent>();
        var op = e.Get<MachineOperatorComponent>();
        var (_, normal, _, up, _) = MachineView.Panel(in t, in m);

        var active = HandsSystem.Active(e);
        if (op.Held != Entity.Null && op.Held.IsAlive() && op.Held.Has<MachineControlComponent>())
        {
            // Other players' hands are not named: theirs is the one that is not active.
            var other = op.HeldHand != Entity.Null ? op.HeldHand : HandsSystem.All(e).FirstOrDefault(h => h != active && HandsSystem.Valid(h), Entity.Null);
            if (other != active && HandsSystem.Valid(other))
            {
                bool otherLeft = other.Has<Asswipe.Shared.Components.Hands.HandComponent>() && other.Get<Asswipe.Shared.Components.Hands.HandComponent>().Left;
                var (heldPos, heldRot) = ControlGripPose(in t, op.Held, otherLeft, normal, up, hovering: false);
                Put(other, Job.Hold, heldPos, heldRot, normal);
            }
        }

        var control = op.Grab != Entity.Null ? op.Grab : op.Hover;
        if (control != Entity.Null && control.IsAlive() && control.Has<MachineControlComponent>())
        {
            bool activeLeft = active.Has<Asswipe.Shared.Components.Hands.HandComponent>() && active.Get<Asswipe.Shared.Components.Hands.HandComponent>().Left;
            var (ctrlPos, ctrlRot) = ControlGripPose(in t, control, activeLeft, normal, up, hovering: op.Grab == Entity.Null);
            Put(active, Job.Panel, ctrlPos, ctrlRot, normal);
        }
        else
        {
            var target = MachineCursor.SurfacePoint(in t, in m, op.Cursor) + (normal * HoverPanel).ToDouble();
            Put(active, Job.Panel, target, normal, up);
        }
    }

    private void AtBay(Entity e)
    {
        if (!e.Has<BayGripComponent>()) return;
        var grip = e.Get<BayGripComponent>();
        if (!grip.Machine.IsAlive() || !grip.Machine.Has<BoardBayComponent>()) return;
        var bay = grip.Machine.Get<BoardBayComponent>();
        var frame = BoardBays.MountFrame(BoardBays.FrameOf(in grip.Machine.Get<TransformComponent>(), in bay), in bay);
        if (grip.MountHand != Entity.Null)
            Put(grip.MountHand, Job.Bay, frame.World(new Vector2(grip.MountAt, BoardBays.MountTop), 0.06f),
                frame.Normal, frame.Up);
        if (grip.BoardHand != Entity.Null)
            Put(grip.BoardHand, Job.Bay, frame.World(grip.BoardAt), frame.Normal, frame.Up);
    }

    private static bool TryArm(Entity hand, out Vector3D<double> shoulder, out float reach)
    {
        shoulder = default;
        reach = 0f;
        if (!SkeletonHierarchy.TryGetParent(hand, out var fore) ||
            !SkeletonHierarchy.TryGetParent(fore, out var upper))
            return false;
        Vector3D<double> P(Entity b) => SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation();
        shoulder = P(upper);
        reach = (float)((shoulder - P(fore)).Length + (P(fore) - P(hand)).Length);
        return reach > 0.1f && float.IsFinite(reach);
    }

    /// <summary>Claims a hand for a target with an anatomical outward elbow pole so the forearm never clips the torso.</summary>
    private static void SetHand(Entity e, string bone, in Vector3D<double> position, Quaternion rotation)
    {
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        var body = e.Get<TransformComponent>();
        bool isLeft = bone.EndsWith(".L", StringComparison.Ordinal);
        float side = isLeft ? 1f : -1f; // +X is character left, -X is character right
        Vector3D<double> elbowPole = body.Position + Vector3.Transform(new Vector3(side * 0.48f, 1.04f, 0.08f), body.Rotation).ToDouble();
        for (int i = 0; i < chains.Count; i++)
        {
            if (!string.Equals(chains[i].EndEffectorBone, bone, StringComparison.Ordinal)) continue;
            var spec = chains[i];
            spec.TargetPosition = position;
            spec.TargetRotation = rotation;
            spec.HasTargetRotation = spec.TargetIsSocket = spec.HasEffectorSocket;
            spec.PolePosition = elbowPole;
            spec.HasPole = true;
            spec.Claimed = true;
            chains[i] = spec;
        }
    }

    /// <summary>Gives a hand back its rotation and socket settings, unless another layer has claimed it this frame.</summary>
    private static void Release(Entity e, string bone)
    {
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        for (int i = 0; i < chains.Count; i++)
        {
            if (chains[i].Claimed || !string.Equals(chains[i].EndEffectorBone, bone, StringComparison.Ordinal)) continue;
            var spec = chains[i];
            spec.HasTargetRotation = spec.TargetIsSocket = false;
            spec.HasPole = false;
            chains[i] = spec;
        }
    }
}
