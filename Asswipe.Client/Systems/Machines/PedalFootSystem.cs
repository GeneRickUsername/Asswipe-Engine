using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Puts the foot of whoever sits at a machine with pedals on the one they press, with FABRIK from the hips down, and keeps it over the
/// last one in between. Runs at the IkPriority pose stage, called by <see cref="HolsterSystem"/>.
/// </summary>
public sealed class PedalFootSystem : EntitySystem
{
    /// <summary>How long (s) a foot takes to a pedal, and back to where it was.</summary>
    public const float BlendSeconds = 0.18f;

    private sealed class Foot
    {
        public string Bone = "";
        /// <summary>Where it set off from and where it is, in the character's space, and how far along it is (0..1).</summary>
        public Vector3 From, Now;
        public float Done;
        public Entity Pedal = Entity.Null;
        public IKSolverKind Solver;
    }

    private readonly Dictionary<Entity, Foot> _feet = new();

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void Update(float deltaTime)
    {
        foreach (var e in _feet.Keys)
            if (!SkeletonHierarchy.IsAlive(e)) _feet.Remove(e);
    }

    public static string BoneOf(Limb leg) => leg == Limb.LegL ? "foot.L" : "foot.R";

    public void PoseRig(Entity e, float dt)
    {
        var pedal = Entity.Null;
        if (e.Has<MachineOperatorComponent>() && e.Get<MachineOperatorComponent>() is var op && SkeletonHierarchy.IsAlive(op.Foot) && op.Foot.Has<PedalComponent>() &&
            SkeletonHierarchy.IsAlive(op.Machine)) pedal = op.Foot;
        bool known = _feet.TryGetValue(e, out var foot);
        if (!known && pedal == Entity.Null) return;
        if (!e.Has<FabrikChainSourceComponent>() || e.Get<FabrikChainSourceComponent>().Chains is not { } chains) return;

        var bone = pedal != Entity.Null && Pedals.Foot(e) is { } leg ? BoneOf(leg) : foot?.Bone;
        if (bone == null) return;
        if (foot != null && foot.Bone != bone) { Release(chains, foot); foot = null; }
        if (!HolsterSystem.TryBone(e, bone, out var ankle)) return;
        var body = e.Get<TransformComponent>();
        var back = Quaternion.Inverse(body.Rotation);
        Vector3 rests = Vector3.Transform((SkeletonHierarchy.ComputeWorldMatrix(ankle).GetTranslation() - body.Position).ToFloat(), back);
        if (foot == null) _feet[e] = foot = new Foot { Bone = bone, From = rests, Now = rests, Solver = chains.Find(c => c.EndEffectorBone == bone).Solver };
        if (foot.Pedal != pedal) (foot.Pedal, foot.From, foot.Done) = (pedal, foot.Now, 0f);
        foot.Done = MathF.Min(1f, foot.Done + dt / BlendSeconds);
        if (pedal == Entity.Null && foot.Done >= 1f)
        {
            Release(chains, foot);
            _feet.Remove(e);
            return;
        }

        Vector3 to = rests;
        if (pedal != Entity.Null)
        {
            var control = pedal.Get<MachineControlComponent>();
            var tread = MachineControlGeometry.ToWorld(e.Get<MachineOperatorComponent>().Machine.Get<TransformComponent>(), MachineControlGeometry.LocalHandle(control, control.Value));
            to = Vector3.Transform((tread - body.Position).ToFloat(), back) + pedal.Get<PedalComponent>().Ankle;
        }
        foot.Now = Vector3.Lerp(foot.From, to, foot.Done * foot.Done * (3f - 2f * foot.Done));
        for (int i = 0; i < chains.Count; i++)
        {
            if (chains[i].EndEffectorBone != bone) continue;
            var spec = chains[i];
            spec.TargetPosition = body.Position + Vector3.Transform(foot.Now, body.Rotation).ToDouble();
            (spec.HasTargetRotation, spec.TargetIsSocket) = (false, false);
            (spec.Solver, spec.Claimed) = (IKSolverKind.Fabrik, true);
            chains[i] = spec;
        }
    }

    private static void Release(List<FabrikChainSpec> chains, Foot foot)
    {
        for (int i = 0; i < chains.Count; i++)
            if (chains[i].EndEffectorBone == foot.Bone) chains[i] = chains[i] with { Solver = foot.Solver };
    }
}
