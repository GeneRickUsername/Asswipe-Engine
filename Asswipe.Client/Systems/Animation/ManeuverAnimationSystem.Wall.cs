using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Wall runs and ledges: the talk's "find what looks the stupidest" (13:20) and ledge climb (11:37) refinements.
/// </summary>
public sealed partial class ManeuverAnimationSystem
{
    /// <summary>Jump lean: most the body leans into the travel at take-off and back at the end of a jump (degrees).</summary>
    public float JumpLeanMax = 14f;
    /// <summary>Last frame's jump lean (degrees, + = forward into the travel) (tests, debug).</summary>
    public float LastJumpLean { get; private set; }
    private readonly RigMap<(float Angle, float Velocity)> _jumpLean = new();

    /// <summary>
    /// A jump leans the body forward into the direction of travel while it rises and back while it comes down, by the
    /// vertical speed (full at take-off speed), sprung, and weighted by the jump layer so it eases in and out with it.
    /// A standing jump leans a little over its facing.
    /// </summary>
    private void LeanIntoJump(Entity rig, Entity rootBone, in CombatMovementComponent move, in PoseEvaluationEvent ev, float air, bool record)
    {
        const float deg = MathF.PI / 180f;
        if (!rig.Has<TransformComponent>()) return;
        Quaternion rigRot = rig.Get<TransformComponent>().Rotation;
        Vector3 up = Vector3.Transform(Vector3.UnitY, rigRot);
        float vUp = Vector3.Dot(move.Velocity, up);
        Vector3 h = move.Velocity - up * vUp;
        Vector3 hBody = Vector3.Transform(h, Quaternion.Inverse(rigRot));
        hBody.Y = 0f;
        float speed = hBody.Length();
        Vector3 dir = speed > 0.3f ? hBody / speed : Vector3.UnitZ;
        float travel = Math.Clamp(0.35f + speed / 4f, 0.35f, 1f);
        bool inAir = move.Mode == MovementMode.Airborne && !move.Grounded;
        float want = inAir ? Math.Clamp(vUp / MathF.Max(1f, move.JumpSpeed), -1f, 1f) * JumpLeanMax * travel : 0f;
        var (a, v) = _jumpLean.GetValueOrDefault(rig);
        SpringDamper.Step(ref a, ref v, want, 3.5f, 0.85f, MathF.Max(0f, ev.DeltaTime));
        if (!inAir && MathF.Abs(a) < 0.05f && MathF.Abs(v) < 0.05f) { _jumpLean.Remove(rig); if (record) LastJumpLean = 0f; return; }
        _jumpLean[rig] = (a, v);
        float angle = a * Math.Clamp(air, 0f, 1f);
        if (record) LastJumpLean = angle;
        if (MathF.Abs(angle) < 0.01f) return;
        // About up x dir by +a the top turns toward dir (forward into the travel).
        Vector3 axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, dir));
        float hip = _grounding.HipHeight(rig, ev.WorkingBones);
        RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, Quaternion.CreateFromAxisAngle(axis, angle * deg), new Vector3(0f, hip, 0f), Vector3.Zero);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Keeping the body out of walls
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>How close a joint may come to a wall face (m): about a limb's thickness.</summary>
    public float WallBoneClearance = 0.08f;
    /// <summary>Largest lean back and largest shift the wall correction uses (degrees, m).</summary>
    public float MaxWallAvoidLean = 35f;
    public float MaxWallAvoidShift = 0.25f;

    /// <summary>Per rig: wall faces near the body this frame (world point, normal), for the pose and the hands.</summary>
    private readonly RigMap<List<(Vector3D<double> Point, Vector3 Normal)>> _nearWalls = new();
    /// <summary>Last frame's wall correction (the player): lean back (degrees) and shift (m) (tests, debug).</summary>
    public (float Lean, float Shift) LastWallAvoid { get; private set; }

    private static readonly string[] UpperBones = { "spine", "chest", "neck", "head", "shoulder.L", "shoulder.R", "upper_arm.L", "upper_arm.R" };
    private static readonly string[] LowerBones = { "hips", "thigh.L", "thigh.R", "shin.L", "shin.R", "foot.L", "foot.R", "forearm.L", "forearm.R" };
    private static readonly Vector3[] AvoidDirections = Enumerable.Range(0, 8)
        .Select(i => new Vector3(MathF.Sin(i * MathF.PI / 4f), 0f, MathF.Cos(i * MathF.PI / 4f))).ToArray();

    /// <summary>Finds the wall faces within reach of the body (rays round it at knee, chest and head height).</summary>
    private List<(Vector3D<double> Point, Vector3 Normal)> FindNearWalls(Entity rig)
    {
        if (!_nearWalls.TryGetValue(rig, out var list)) _nearWalls[rig] = list = new();
        list.Clear();
        if (!rig.Has<TransformComponent>()) return list;
        var t = rig.Get<TransformComponent>();
        Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
        foreach (float h in new[] { 0.45f, 1.1f, 1.6f })
        {
            Vector3 origin = (t.Position + (up * h).ToDouble()).ToFloat();
            foreach (var d in AvoidDirections)
            {
                Vector3 dir = Vector3.Transform(d, t.Rotation);
                if (!Core.WorldQuery.RaycastWorld(origin, dir, 1.0f, out var hit) || MathF.Abs(Vector3.Dot(hit.Normal, up)) > 0.7f) continue;
                var point = (origin + dir * hit.Distance).ToDouble();
                bool known = false;
                foreach (var (p, n) in list)
                    if (Vector3.Dot(n, hit.Normal) > 0.97f && MathF.Abs(Vector3.Dot((point - p).ToFloat(), n)) < 0.05f) { known = true; break; }
                if (!known) list.Add((point, Vector3.Normalize(hit.Normal)));
            }
        }
        return list;
    }

    /// <summary>
    /// Keeps the posed body out of nearby walls (secondary IK for the whole body). The body comes to rest at
    /// <see cref="CombatMovementComponent.WallClearance"/> from a wall, but a key, a stride or the acceleration tilt can still
    /// put a head, a shoulder or a knee past the face. The upper body leans back from the wall about the feet just enough to
    /// clear it, then whatever is still in (knees, hips, elbows) shifts the body out. The hands are pushed out at IkOverrides.
    /// </summary>
    private void KeepOffWalls(Entity rig, Entity rootBone, in PoseEvaluationEvent ev, bool record)
    {
        var walls = FindNearWalls(rig);
        if (record) LastWallAvoid = (0f, 0f);
        if (walls.Count == 0) return;
        var frame = PoseAuthoring.GetRigFrame(rig);
        Quaternion toChar = Quaternion.Inverse(frame.Rotation);
        var bones = Bones(rig);
        float leanTotal = 0f, shiftTotal = 0f;
        foreach (var (point, normal) in walls)
        {
            Vector3 p = frame.ToLocal(point);
            Vector3 n = Vector3.Transform(normal, toChar);
            n.Y = 0f;
            if (n.LengthSquared() < 1e-4f) continue;
            n = Vector3.Normalize(n);

            // Lean the upper body back from the face, about the feet.
            float lean = 0f;
            foreach (string b in UpperBones)
            {
                if (!bones.TryGetValue(b, out var bone)) continue;
                Vector3 c = RigPoseMath.CharPosition(rig, bone, ev.WorkingBones);
                float pen = WallBoneClearance - Vector3.Dot(c - p, n);
                if (pen <= 0f || c.Y < 0.3f) continue;
                lean = MathF.Max(lean, MathF.Asin(Math.Clamp(pen / c.Y, 0f, 0.9f)));
            }
            lean = MathF.Min(lean, MaxWallAvoidLean * MathF.PI / 180f);
            if (lean > 1e-4f)
            {
                Vector3 axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, n)); // +angle turns the top toward n
                RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, Quaternion.CreateFromAxisAngle(axis, lean), Vector3.Zero, Vector3.Zero);
                leanTotal += lean;
            }

            // Shift the body out by whatever is still in.
            float shift = 0f;
            foreach (string b in LowerBones.Concat(UpperBones))
            {
                if (!bones.TryGetValue(b, out var bone)) continue;
                Vector3 c = RigPoseMath.CharPosition(rig, bone, ev.WorkingBones);
                shift = MathF.Max(shift, WallBoneClearance - Vector3.Dot(c - p, n));
            }
            shift = MathF.Min(shift, MaxWallAvoidShift);
            if (shift > 1e-4f)
            {
                RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, Quaternion.Identity, Vector3.Zero, n * shift);
                shiftTotal += shift;
            }
        }
        if (record) LastWallAvoid = (leanTotal * 180f / MathF.PI, shiftTotal);
    }

    /// <summary>A hand the pose puts nearer a wall face than <paramref name="clearance"/> is claimed and pushed back out.</summary>
    private void PushHandsOutOfWalls(Entity rig, List<FabrikChainSpec> chains, IReadOnlyList<(Vector3D<double> Point, Vector3 Normal)> walls, float clearance)
    {
        if (walls.Count == 0) return;
        var bones = Bones(rig);
        for (int i = 0; i < chains.Count; i++)
        {
            var spec = chains[i];
            if (spec.Claimed || spec.EndEffectorBone is not ("hand.L" or "hand.R")) continue;
            if (!bones.TryGetValue(spec.EndEffectorBone, out var effector) || !SkeletonHierarchy.IsAlive(effector)) continue;
            var posed = SkeletonHierarchy.ComputeWorldMatrix(effector).GetTranslation();
            var target = posed;
            bool near = false;
            foreach (var (point, n) in walls)
            {
                float gap = Vector3.Dot((target - point).ToFloat(), n);
                if (gap > clearance + 0.04f) continue;
                near = true;
                if (gap < clearance) target += (n * (clearance - gap)).ToDouble();
            }
            if (!near) continue;
            spec.TargetPosition = target;
            spec.HasTargetRotation = false;
            spec.TargetIsSocket = false;
            spec.Claimed = true;
            chains[i] = spec;
        }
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

        if (!ledge) { ev.Blend(LedgeHangPose, Math.Clamp(w, 0f, 1f)); return false; } // let go: fading out under the jump pose
        // What was there before (the jump pose) under the catch.
        if (air > 0.001f) ev.Blend(JumpUpPose, air * (1f - Math.Clamp(w, 0f, 1f)));
        ev.Blend(LedgeHangPose, Math.Clamp(w, 0f, 1f));
        if (over > 0.001f) ev.Blend(CrouchPose, over);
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
