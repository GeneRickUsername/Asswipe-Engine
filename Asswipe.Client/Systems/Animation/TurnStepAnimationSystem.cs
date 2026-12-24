using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Silk.NET.Maths;
using Vector3 = System.Numerics.Vector3;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Idle turn stepping. While a character stands still, its feet stay planted where they are in the world instead of
/// spinning with the body; once a foot is more than <see cref="StepDistance"/> from where the gait wants it (the body has
/// turned past the threshold, or shuffled), it steps there on a short arc, one foot at a time, the one that is further
/// off first. Moving, airborne, crouched, mid-maneuver or kicking hands the feet back to the gait.
///
/// Runs at the IkOverrides stage, after ProceduralLocomotionSystem placed the gait's foot targets, which it reads as
/// where each foot should end up.
/// </summary>
public sealed partial class TurnStepAnimationSystem : EntitySystem
{
    [Dependency] private CombatActionSystem _combat = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    /// <summary>How far (m) a planted foot may drift from its gait target before it steps.</summary>
    public float StepDistance = 0.1f;
    /// <summary>Seconds per step.</summary>
    public float StepTime = 0.2f;
    /// <summary>Foot lift at the middle of a step (m).</summary>
    public float StepHeight = 0.09f;
    /// <summary>Above this ground speed (m/s) the gait has the feet.</summary>
    public float IdleSpeed = 0.3f;

    private static readonly string[] Feet = { "foot.L", "foot.R" };

    private sealed class FootState
    {
        public Vector3D<double> Planted;
        public Vector3D<double> From;
        public float StepT = -1f;
    }

    private readonly Dictionary<Entity, FootState[]> _rigs = new();

    /// <summary>Steps taken per rig (tests, debug).</summary>
    public readonly Dictionary<Entity, int> Steps = new();
    /// <summary>Last frame's distance from planted to gait target per rig, largest foot (tests, debug).</summary>
    public readonly Dictionary<Entity, float> LastDrift = new();

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.IkOverrides) return;
        Entity rig = ev.RootEntity;
        if (rig.Has<CreatureRigComponent>() || !rig.Has<CombatMovementComponent>() || !rig.Has<FabrikChainSourceComponent>()) return;
        var chains = rig.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        var move = rig.Get<CombatMovementComponent>();

        Vector3 up = rig.Has<TransformComponent>() ? Vector3.Transform(Vector3.UnitY, rig.Get<TransformComponent>().Rotation) : Vector3.UnitY;
        float speed = Upright.Level(move.Velocity, up).Length();
        bool idle = move.Grounded && move.Maneuver == Maneuver.None && move.Crouch < 0.3f && speed < IdleSpeed && !Kicking(rig);
        if (!idle) { _rigs.Remove(rig); return; }

        if (!_rigs.TryGetValue(rig, out var feet))
        {
            feet = new[] { new FootState(), new FootState() };
            for (int f = 0; f < 2; f++) feet[f].Planted = new Vector3D<double>(double.NaN);
            _rigs[rig] = feet;
        }

        Span<int> index = stackalloc int[2] { -1, -1 };
        for (int i = 0; i < chains.Count; i++)
            for (int f = 0; f < 2; f++)
                if (chains[i].EndEffectorBone == Feet[f]) index[f] = i;
        if (index[0] < 0 || index[1] < 0) return;

        float dt = MathF.Max(0f, ev.DeltaTime);
        bool stepping = feet[0].StepT >= 0f || feet[1].StepT >= 0f;
        int worst = -1;
        float worstDrift = 0f;
        for (int f = 0; f < 2; f++)
        {
            var ideal = chains[index[f]].TargetPosition;
            if (!double.IsFinite(ideal.X)) continue;
            if (!double.IsFinite(feet[f].Planted.X)) feet[f].Planted = ideal;
            float drift = Horizontal(ideal - feet[f].Planted, up);
            if (drift > worstDrift) { worstDrift = drift; worst = f; }
        }
        LastDrift[rig] = worstDrift;
        if (!stepping && worst >= 0 && worstDrift > StepDistance)
        {
            feet[worst].From = feet[worst].Planted;
            feet[worst].StepT = 0f;
            Steps[rig] = Steps.GetValueOrDefault(rig) + 1;
        }

        for (int f = 0; f < 2; f++)
        {
            var spec = chains[index[f]];
            var ideal = spec.TargetPosition;
            if (!double.IsFinite(ideal.X)) continue;
            var foot = feet[f];
            if (foot.StepT >= 0f)
            {
                foot.StepT = MathF.Min(1f, foot.StepT + dt / MathF.Max(0.05f, StepTime));
                float t = foot.StepT * foot.StepT * (3f - 2f * foot.StepT);
                var pos = foot.From + (ideal - foot.From) * t + (up * (StepHeight * MathF.Sin(MathF.PI * foot.StepT))).ToDouble();
                spec.TargetPosition = pos;
                if (foot.StepT >= 1f) { foot.Planted = ideal; foot.StepT = -1f; }
            }
            else
            {
                // Planted: same height as the gait wants (terrain), but stays put across the ground.
                double lift = Vector3D.Dot(ideal - foot.Planted, up.ToDouble());
                spec.TargetPosition = foot.Planted + up.ToDouble() * lift;
            }
            chains[index[f]] = spec;
        }
    }

    private static float Horizontal(Vector3D<double> d, Vector3 up)
    {
        Vector3 v = d.ToFloat();
        return (v - up * Vector3.Dot(v, up)).Length();
    }

    /// <summary>A kick (an attack with a leg override) has the legs.</summary>
    private bool Kicking(Entity rig)
    {
        if (!rig.Has<CombatActionComponent>()) return false;
        var a = rig.Get<CombatActionComponent>();
        if (a.State is not (CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery)) return false;
        return CombatActionSystem.CurrentAttack(_combat.CurrentWeapon(rig), a)?.Lower != null;
    }
}
