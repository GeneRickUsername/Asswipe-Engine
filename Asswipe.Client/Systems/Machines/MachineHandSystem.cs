using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// The operator's right hand: hovers over the panel where the cursor is, and takes hold of (and rides) the held control.
/// Runs at the IkPriority pose stage, called by <see cref="HolsterSystem"/> after the weapon hand layers.
/// </summary>
public sealed class MachineHandSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    private const string Hand = "hand.R";
    /// <summary>How far the hand stays off the panel, and off a control it has not taken (m).</summary>
    public const float HoverPanel = 0.06f, HoverControl = 0.035f;

    private readonly HashSet<Entity> _driving = new();

    public override void Update(float deltaTime) => _driving.RemoveWhere(e => !SkeletonHierarchy.IsAlive(e));

    public void PoseRig(Entity e)
    {
        if (!e.Has<FabrikChainSourceComponent>()) return;
        var machine = MachineInteraction.Operating(Core.World, e);
        if (machine == Entity.Null || !machine.IsAlive() || !machine.Has<MachineComponent>())
        {
            if (_driving.Remove(e)) SetHand(e, null, default);
            return;
        }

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
        if (TryArm(e, out var shoulder, out float reach))
        {
            Vector3 to = target - shoulder;
            if (to.Length() > reach) target = shoulder + Vector3.Normalize(to) * reach;
        }
        _driving.Add(e);
        SetHand(e, target, HolsterSystem.LookRotation(-normal, up));
    }

    private static bool TryArm(Entity rig, out Vector3 shoulder, out float reach)
    {
        shoulder = default;
        reach = 0f;
        if (!HolsterSystem.TryBone(rig, Hand, out var hand) || !SkeletonHierarchy.TryGetParent(hand, out var fore) ||
            !SkeletonHierarchy.TryGetParent(fore, out var upper))
            return false;
        Vector3 P(Entity b) => SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation().ToFloat();
        shoulder = P(upper);
        reach = Vector3.Distance(shoulder, P(fore)) + Vector3.Distance(P(fore), P(hand));
        return reach > 0.1f && float.IsFinite(reach);
    }

    /// <summary>Claims the right hand for a target, or (null) gives back its rotation and socket settings.</summary>
    private static void SetHand(Entity e, Vector3? position, Quaternion rotation)
    {
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        for (int i = 0; i < chains.Count; i++)
        {
            if (!string.Equals(chains[i].EndEffectorBone, Hand, StringComparison.Ordinal)) continue;
            var spec = chains[i];
            bool socket = position != null && spec.HasEffectorSocket;
            if (position is { } p) { spec.TargetPosition = p.ToDouble(); spec.Claimed = true; spec.TargetRotation = rotation; }
            spec.HasTargetRotation = socket;
            spec.TargetIsSocket = socket;
            chains[i] = spec;
        }
    }
}
