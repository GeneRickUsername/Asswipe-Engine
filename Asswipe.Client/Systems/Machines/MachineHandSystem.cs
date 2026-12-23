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
/// Switching hands passes the panel, and any control being held, to the other hand. Also puts the hands on a board bay's
/// mount and board (<see cref="BayGripComponent"/>).
/// Runs at the IkPriority pose stage, called by <see cref="HolsterSystem"/> after the weapon hand layers.
/// </summary>
public sealed class MachineHandSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>How far the hand stays off the panel, and off a control it has not taken (m).</summary>
    public const float HoverPanel = 0.06f, HoverControl = 0.035f;

    /// <summary>The hand bones this put somewhere last frame.</summary>
    private readonly Dictionary<Entity, List<string>> _driving = new();
    private readonly List<(Entity Hand, string Bone, Vector3D<double> Target, Quaternion Rotation)> _hands = new();

    public override void Update(float deltaTime)
    {
        foreach (var e in _driving.Keys)
            if (!SkeletonHierarchy.IsAlive(e)) _driving.Remove(e);
    }

    public void PoseRig(Entity e)
    {
        if (!e.Has<FabrikChainSourceComponent>()) return;
        _hands.Clear();
        AtPanel(e);
        AtBay(e);

        if (_driving.TryGetValue(e, out var before))
            foreach (var bone in before)
                if (!_hands.Any(h => h.Bone == bone)) Release(e, bone);
        if (_hands.Count == 0) { _driving.Remove(e); return; }
        _driving[e] = _hands.Select(h => h.Bone).ToList();

        foreach (var (hand, bone, wanted, rotation) in _hands)
        {
            var target = wanted;
            // Never past the arm: something far gets a straight arm toward it.
            if (TryArm(hand, out var shoulder, out float reach))
            {
                Vector3 to = (target - shoulder).ToFloat();
                if (to.Length() > reach) target = shoulder + (Vector3.Normalize(to) * reach).ToDouble();
            }
            SetHand(e, bone, target, rotation);
        }
    }

    private void Put(Entity hand, Vector3D<double> target, Vector3 normal, Vector3 up)
    {
        if (HandsSystem.Valid(hand) && hand.Has<BoneComponent>())
            _hands.Add((hand, hand.Get<BoneComponent>().BoneName, target, HolsterSystem.LookRotation(-normal, up)));
    }

    private void AtPanel(Entity e)
    {
        var machine = MachineInteraction.Operating(Core.World, e);
        if (machine == Entity.Null || !machine.IsAlive() || !machine.Has<MachineComponent>()) return;
        var t = machine.Get<TransformComponent>();
        var m = machine.Get<MachineComponent>();
        var op = e.Get<MachineOperatorComponent>();
        var (_, normal, _, up, _) = MachineView.Panel(in t, in m);

        Vector3D<double> target;
        var control = op.Grab != Entity.Null ? op.Grab : op.Hover;
        if (control != Entity.Null && control.IsAlive() && control.Has<MachineControlComponent>())
        {
            var c = control.Get<MachineControlComponent>();
            target = MachineControlGeometry.ToWorld(in t, MachineControlGeometry.LocalHandle(in c, c.Value));
            if (op.Grab == Entity.Null) target += (normal * HoverControl).ToDouble();
        }
        else target = MachineCursor.SurfacePoint(in t, in m, op.Cursor) + (normal * HoverPanel).ToDouble();
        Put(HandsSystem.Active(e), target, normal, up);
    }

    private void AtBay(Entity e)
    {
        if (!e.Has<BayGripComponent>()) return;
        var grip = e.Get<BayGripComponent>();
        if (!grip.Machine.IsAlive() || !grip.Machine.Has<BoardBayComponent>()) return;
        var bay = grip.Machine.Get<BoardBayComponent>();
        var frame = BoardBays.MountFrame(BoardBays.FrameOf(in grip.Machine.Get<TransformComponent>(), in bay), in bay);
        if (grip.MountHand != Entity.Null)
            Put(grip.MountHand, frame.World(new Vector2(grip.MountAt, BoardBays.MountTop), 0.06f),
                frame.Normal, frame.Up);
        if (grip.BoardHand != Entity.Null)
            Put(grip.BoardHand, frame.World(grip.BoardAt), frame.Normal, frame.Up);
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

    /// <summary>Claims a hand for a target.</summary>
    private static void SetHand(Entity e, string bone, in Vector3D<double> position, Quaternion rotation)
    {
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        for (int i = 0; i < chains.Count; i++)
        {
            if (!string.Equals(chains[i].EndEffectorBone, bone, StringComparison.Ordinal)) continue;
            var spec = chains[i];
            spec.TargetPosition = position;
            spec.TargetRotation = rotation;
            spec.HasTargetRotation = spec.TargetIsSocket = spec.HasEffectorSocket;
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
            chains[i] = spec;
        }
    }
}
