using System.Numerics;
using Arch.Core.Extensions;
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
/// Switching hands passes the panel, and any control being held, to the other hand.
/// Runs at the IkPriority pose stage, called by <see cref="HolsterSystem"/> after the weapon hand layers.
/// </summary>
public sealed class MachineHandSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>How far the hand stays off the panel, and off a control it has not taken (m).</summary>
    public const float HoverPanel = 0.06f, HoverControl = 0.035f;

    /// <summary>The hand bone each operator has on the panel.</summary>
    private readonly Dictionary<Entity, string> _driving = new();

    public override void Update(float deltaTime)
    {
        foreach (var e in _driving.Keys)
            if (!SkeletonHierarchy.IsAlive(e)) _driving.Remove(e);
    }

    public void PoseRig(Entity e)
    {
        if (!e.Has<FabrikChainSourceComponent>()) return;
        var machine = MachineInteraction.Operating(Core.World, e);
        bool operating = machine != Entity.Null && machine.IsAlive() && machine.Has<MachineComponent>();
        var hand = operating ? HandsSystem.Active(e) : Entity.Null;
        string? bone = HandsSystem.Valid(hand) && hand.Has<BoneComponent>() ? hand.Get<BoneComponent>().BoneName : null;
        if (_driving.TryGetValue(e, out var last) && last != bone)
        {
            _driving.Remove(e);
            Release(e, last);
        }
        if (bone == null) return;

        var t = machine.Get<TransformComponent>();
        var m = machine.Get<MachineComponent>();
        var op = e.Get<MachineOperatorComponent>();
        var (_, normal, _, up, _) = MachineView.Panel(in t, in m);

        Vector3 target;
        var control = op.Grab != Entity.Null ? op.Grab : op.Hover;
        if (control != Entity.Null && control.IsAlive() && control.Has<MachineControlComponent>())
        {
            var c = control.Get<MachineControlComponent>();
            target = MachineControlGeometry.ToWorld(in t, MachineControlGeometry.LocalHandle(in c, c.Value));
            if (op.Grab == Entity.Null) target += normal * HoverControl;
        }
        else target = MachineCursor.SurfacePoint(in t, in m, op.Cursor) + normal * HoverPanel;

        // Never past the arm: a far panel gets a straight arm toward it.
        if (TryArm(hand, out var shoulder, out float reach))
        {
            Vector3 to = target - shoulder;
            if (to.Length() > reach) target = shoulder + Vector3.Normalize(to) * reach;
        }
        _driving[e] = bone;
        SetHand(e, bone, target, HolsterSystem.LookRotation(-normal, up));
    }

    private static bool TryArm(Entity hand, out Vector3 shoulder, out float reach)
    {
        shoulder = default;
        reach = 0f;
        if (!SkeletonHierarchy.TryGetParent(hand, out var fore) ||
            !SkeletonHierarchy.TryGetParent(fore, out var upper))
            return false;
        Vector3 P(Entity b) => SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation().ToFloat();
        shoulder = P(upper);
        reach = Vector3.Distance(shoulder, P(fore)) + Vector3.Distance(P(fore), P(hand));
        return reach > 0.1f && float.IsFinite(reach);
    }

    /// <summary>Claims a hand for a target on the panel.</summary>
    private static void SetHand(Entity e, string bone, Vector3 position, Quaternion rotation)
    {
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        for (int i = 0; i < chains.Count; i++)
        {
            if (!string.Equals(chains[i].EndEffectorBone, bone, StringComparison.Ordinal)) continue;
            var spec = chains[i];
            spec.TargetPosition = position.ToDouble();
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
