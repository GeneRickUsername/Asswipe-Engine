using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Extensions;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Wall runs and ledges: the talk's "find what looks the stupidest" (13:20) and ledge climb (11:37) refinements.
/// </summary>
public sealed partial class ManeuverAnimationSystem
{
    // ---------------------------------------------------------------------------------------------------------
    // Wall run
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>Wall lean spring: natural frequency (Hz) and damping ratio.</summary>
    public float WallLeanFrequency = 3.5f;
    public float WallLeanDamping = 0.75f;
    /// <summary>Largest lean off the wall (degrees).</summary>
    public float MaxWallLean = 60f;

    private readonly Dictionary<Entity, (float Weight, float Velocity, Vector3 Normal, float Distance)> _wall = new();

    /// <summary>Last frame's wall-run lean (degrees, the player) (tests, debug).</summary>
    public float LastWallLean { get; private set; }

    private float StepWallLean(Entity rig, in CombatMovementComponent move, float dt)
    {
        bool on = move.Mode == MovementMode.WallRun && move.WallNormal.LengthSquared() > 0.5f;
        if (!on && !_wall.ContainsKey(rig)) { if (move.PlayerControlled) LastWallLean = 0f; return 0f; }
        var st = _wall.TryGetValue(rig, out var prev) ? prev : (0f, 0f, move.WallNormal, 0.6f);
        float w = st.Item1, v = st.Item2;
        SpringDamper.Step(ref w, ref v, on ? 1f : 0f, WallLeanFrequency, WallLeanDamping, MathF.Max(0f, dt));
        w = Math.Clamp(w, 0f, 1.1f);
        Vector3 normal = on ? move.WallNormal : st.Item3;
        float distance = st.Item4;
        if (on && rig.Has<TransformComponent>())
        {
            // How far the hips are from the wall decides how far the body has to lean for the feet to reach it.
            var t = rig.Get<TransformComponent>();
            Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
            var hips = (t.Position + (up * 0.95f).ToDouble()).ToFloat();
            distance = Core.WorldQuery.RaycastWorld(hips, -normal, 2f, out var hit) ? hit.Distance : 0.6f;
        }
        if (!on && w <= 1e-3f && MathF.Abs(v) < 1e-2f) { _wall.Remove(rig); if (move.PlayerControlled) LastWallLean = 0f; return 0f; }
        _wall[rig] = (w, v, normal, distance);
        if (_wall.Count > 512) _wall.Clear();
        return w;
    }

    /// <summary>
    /// Leans the body away from the wall about the hips by the angle that puts the feet on it (side runs tip sideways, a
    /// head-on climb tips back), weighted by the lean spring. The run cycle under it keeps the feet moving.
    /// </summary>
    private void LeanOffWall(Entity rig, Entity rootBone, in CombatMovementComponent move, in PoseEvaluationEvent ev, float weight, bool record)
    {
        if (!_wall.TryGetValue(rig, out var st) || !rig.Has<TransformComponent>()) return;
        Quaternion rigRot = rig.Get<TransformComponent>().Rotation;
        Vector3 n = Vector3.Transform(st.Normal, Quaternion.Inverse(rigRot));
        n.Y = 0f;
        if (n.LengthSquared() < 1e-6f) return;
        n = Vector3.Normalize(n);
        float hip = HipHeight(rig, ev.WorkingBones);
        float lean = MathF.Asin(Math.Clamp((st.Distance - 0.06f) / MathF.Max(0.3f, hip), 0.15f, 0.95f)) * 180f / MathF.PI;
        lean = MathF.Min(lean, MaxWallLean) * weight;
        if (record) LastWallLean = lean;
        // About up x n by +a the top turns toward n (away from the wall) and the feet toward the wall.
        Vector3 axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, n));
        var rotation = Quaternion.CreateFromAxisAngle(axis, lean * MathF.PI / 180f);
        RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, rotation, new Vector3(0f, hip, 0f), Vector3.Zero);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Ledge
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>Ledge key spring: natural frequency (Hz) and damping ratio (catching the edge eases in with a little give).</summary>
    public float HangFrequency = 4f;
    public float HangDamping = 0.6f;
    /// <summary>Half the distance between the hands on the edge (m) and the length of one hand step when shimmying.</summary>
    public float GripHalfWidth = 0.24f;
    public float ShimmyStep = 0.3f;

    private readonly Dictionary<Entity, (float Weight, float Velocity)> _hang = new();

    /// <summary>Last frame's ledge weights: Ledge_Hang and the climb's Crouch (tests, debug).</summary>
    public (float Hang, float Crouch) LastLedge { get; private set; }
    /// <summary>Last frame's hand targets on the edge, in character space (tests, debug).</summary>
    public (Vector3 Left, Vector3 Right) LastGrips { get; private set; }

    /// <summary>
    /// Poses a hang or a pull-up. The Ledge_Hang key comes in on a spring when the edge is caught; pulling up, it hands over to
    /// the Crouch key as the body comes over the top (and the crouch spring stands it up after). Returns true while the
    /// ledge owns the pose; false once its spring has let go (the normal layers take over).
    /// </summary>
    private bool PoseLedge(Entity rig, in CombatMovementComponent move, in PoseEvaluationEvent ev, float air, bool record)
    {
        bool hanging = move.Mode == MovementMode.LedgeHang;
        bool climbing = move.Mode == MovementMode.LedgeClimb;
        float t = move.ClimbProgress;
        float over = climbing ? Smooth(Math.Clamp((t - 0.3f) / 0.6f, 0f, 1f)) : 0f;
        float target = hanging ? 1f : climbing ? 1f - over : 0f;
        var (w, v) = _hang.TryGetValue(rig, out var st) ? st : (0f, 0f);
        if (climbing) { w = target; v = 0f; } // the climb's own curve
        else SpringDamper.Step(ref w, ref v, target, HangFrequency, HangDamping, MathF.Max(0f, ev.DeltaTime));
        w = Math.Clamp(w, 0f, 1.1f);
        bool ledge = hanging || climbing;
        if (!ledge && w <= 1e-3f) { _hang.Remove(rig); return false; }
        _hang[rig] = (w, v);

        if (!ledge) { ev.BlendPose(LedgeHangPose, Math.Clamp(w, 0f, 1f)); return false; } // let go: fading out under the jump pose
        // What was there before (the jump pose) under the catch.
        if (air > 0.001f) ev.BlendPose(JumpUpPose, air * (1f - Math.Clamp(w, 0f, 1f)));
        ev.BlendPose(LedgeHangPose, Math.Clamp(w, 0f, 1f));
        if (over > 0.001f) ev.BlendPose(CrouchPose, over);
        if (record) LastLedge = (Math.Clamp(w, 0f, 1f), over);
        return true;
    }

    /// <summary>
    /// The hands on the edge (claimed IK chains) and, hanging, the feet against the wall. Shimmying, each hand is a surveyor
    /// wheel along the edge: planted while the body slides past it, then reaching ahead over the other, half a cycle apart,
    /// so a short shimmy is a small step and a long one a sequence of big ones. Pulling up, the hands hold the edge while
    /// the body rises past them, then let go to the pose as it comes over the top.
    /// </summary>
    private void ClaimLedgeLimbs(Entity rig, in CombatMovementComponent move, List<FabrikChainSpec> chains)
    {
        bool climbing = move.Mode == MovementMode.LedgeClimb;
        float t = move.ClimbProgress;
        // Character space (+X left, +Y up, +Z forward = into the wall). The edge relative to the body:
        float edgeY = move.LedgeHeight - move.ClimbRise;
        float edgeZ = move.LedgeDistance - move.ClimbForward;
        bool hands = !climbing || t < 0.7f;
        bool feet = !climbing || t < 0.32f;
        // Handing back to the pose: the targets slide onto where the keys put the limb before the claim ends, so the
        // release does not snap (the hands and feet are pose-locked, so their committed transforms are the pose).
        float handBack = climbing ? Smooth(Math.Clamp((t - 0.45f) / 0.25f, 0f, 1f)) : 0f;
        float footBack = climbing ? Smooth(Math.Clamp((t - 0.08f) / 0.24f, 0f, 1f)) : 0f;
        var bones = Bones(rig);

        float cycle = 2f * MathF.Max(0.05f, ShimmyStep);
        float speed = MathF.Abs(move.ShimmyVelocity);
        float liftScale = Math.Clamp(speed / 0.3f, 0f, 1f);
        float travel = move.LedgeTravel;
        Vector3 Hand(float side, float phaseOffset)
        {
            float phase = Wrap01(travel / cycle + phaseOffset);
            float along, lift = 0f;
            if (phase < 0.5f) along = float.Lerp(ShimmyStep * 0.5f, -ShimmyStep * 0.5f, phase / 0.5f);
            else
            {
                float u = (phase - 0.5f) / 0.5f;
                float e = u * u * u * (u * (u * 6f - 15f) + 10f);
                along = float.Lerp(-ShimmyStep * 0.5f, ShimmyStep * 0.5f, e);
                lift = MathF.Sin(u * MathF.PI) * 0.07f * liftScale;
            }
            // Travel is + toward the body's left (+X): while planted (first half) a hand drifts from +step/2 to -step/2
            // relative to the body as the body slides past it, then reaches ahead again; backwards it all runs in reverse.
            return new Vector3(side * GripHalfWidth + along, edgeY + 0.03f + lift, edgeZ + 0.03f);
        }

        Vector3 left = Hand(1f, 0f), right = Hand(-1f, 0.5f);
        if (move.PlayerControlled) LastGrips = (left, right);

        for (int i = 0; i < chains.Count; i++)
        {
            var spec = chains[i];
            Vector3 local;
            float back;
            switch (spec.EndEffectorBone)
            {
                case "hand.L" when hands: local = left; back = handBack; break;
                case "hand.R" when hands: local = right; back = handBack; break;
                case "foot.L" when feet: local = new Vector3(0.14f, edgeY - 1.35f, edgeZ - 0.12f); back = footBack; break;
                case "foot.R" when feet: local = new Vector3(-0.14f, edgeY - 1.42f, edgeZ - 0.12f); back = footBack; break;
                default: continue;
            }
            var target = RigPoseMath.ToWorld(rig, local);
            if (back > 0f && bones.TryGetValue(spec.EndEffectorBone, out var effector) && SkeletonHierarchy.IsAlive(effector))
            {
                var posed = SkeletonHierarchy.ComputeWorldMatrix(effector).GetTranslation();
                target += (posed - target) * back;
            }
            spec.TargetPosition = target;
            spec.HasTargetRotation = false;
            spec.TargetIsSocket = false;
            spec.Claimed = true;
            chains[i] = spec;
        }
    }

    private static float Wrap01(float x) => x - MathF.Floor(x);
}
