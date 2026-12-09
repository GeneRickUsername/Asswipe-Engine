using System.Numerics;
using Silk.NET.Maths;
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
    public float WallLeanFrequency = 2.4f;
    public float WallLeanDamping = 0.75f;
    /// <summary>Coming off the wall the lean, the in-plane turn and the feet ease out slower than they came in (Hz,
    /// critically damped), so the body rolls back upright through the jump pose instead of snapping.</summary>
    public float WallLeanOutFrequency = 1.6f;
    /// <summary>How far the body leans out from the wall (degrees, about the hips): running along it, and going up it.</summary>
    public float WallSideLean = 28f;
    public float WallClimbLean = 14f;
    /// <summary>Forward lean into a run along the wall (degrees).</summary>
    public float WallRunForwardLean = 10f;
    /// <summary>Most the body turns in the wall plane to point the pelvis up or down the run (degrees).</summary>
    public float WallRunPitchMax = 55f;
    /// <summary>Last frame's in-plane turn of the body toward the run direction (degrees, + = up) (tests, debug).</summary>
    public float LastWallPitch { get; private set; }
    /// <summary>Last frame's wall-run blend weight (tests, debug).</summary>
    public float LastWallWeight { get; private set; }
    private readonly Dictionary<Entity, (float Angle, float Velocity, Vector3 Normal)> _wallPitch = new();
    /// <summary>Wall-run feet: how far below the hips they land on the wall, the longest step (it grows with speed up to this, see WallGait), how far a swinging
    /// foot comes off the wall, and how thick the foot is (its centre is held this far out of the face).</summary>
    public float WallFootDrop = 0.55f;
    public float WallStride = Asswipe.Shared.Movement.WallGait.MaxStep;
    public float WallFootLift = 0.18f;
    public float WallFootThickness = 0.07f;
    /// <summary>Closest a hand may come to the wall face while wall running (m); IK pushes it out if the key puts it nearer.</summary>
    public float WallHandClearance = 0.1f;

    private readonly Dictionary<Entity, (float Weight, float Velocity, Vector3 Normal, float Distance)> _wall = new();
    /// <summary>Per rig: distance run on the wall (m), the wall feet's surveyor wheel.</summary>
    private readonly Dictionary<Entity, float> _wallTravel = new();

    /// <summary>Last frame's wall-run lean off the wall (degrees, the player) (tests, debug).</summary>
    public float LastWallLean { get; private set; }
    /// <summary>Last frame's wall-run limb targets: the feet (world), each foot's and hand's gap to the face (m) (tests, debug).</summary>
    public (Vector3 FootL, Vector3 FootR, float FootGap, float HandGap) LastWallLimbs { get; private set; }

    private float StepWallLean(Entity rig, in CombatMovementComponent move, float dt)
    {
        bool on = move.Mode == MovementMode.WallRun && move.WallNormal.LengthSquared() > 0.5f;
        if (!on && !_wall.ContainsKey(rig)) { if (move.PlayerControlled) LastWallLean = 0f; _wallTravel.Remove(rig); return 0f; }
        var st = _wall.TryGetValue(rig, out var prev) ? prev : (0f, 0f, move.WallNormal, 0.6f);
        float w = st.Item1, v = st.Item2;
        if (on) SpringDamper.Step(ref w, ref v, 1f, WallLeanFrequency, WallLeanDamping, MathF.Max(0f, dt));
        else SpringDamper.Step(ref w, ref v, 0f, WallLeanOutFrequency, 1f, MathF.Max(0f, dt));
        w = Math.Clamp(w, 0f, 1.1f);
        Vector3 normal = on ? move.WallNormal : st.Item3;
        float distance = st.Item4;
        if (on && rig.Has<TransformComponent>())
        {
            var t = rig.Get<TransformComponent>();
            Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
            var hips = (t.Position + (up * 0.95f).ToDouble()).ToFloat();
            distance = Core.WorldQuery.RaycastWorld(hips, -normal, 2f, out var hit) ? hit.Distance : 0.6f;
            // The feet's wheel turns with the speed in the wall plane.
            Vector3 vel = move.Velocity - normal * Vector3.Dot(move.Velocity, normal);
            _wallTravel[rig] = _wallTravel.GetValueOrDefault(rig) + vel.Length() * MathF.Max(0f, dt);
        }
        if (!on && w <= 1e-3f && MathF.Abs(v) < 1e-2f) { _wall.Remove(rig); _wallTravel.Remove(rig); if (move.PlayerControlled) LastWallLean = 0f; return 0f; }
        _wall[rig] = (w, v, normal, distance);
        if (_wall.Count > 512) { _wall.Clear(); _wallTravel.Clear(); }
        return w;
    }

    /// <summary>
    /// The wall-run body: leaned out from the wall about the hips (more running along it, less going up it, where the body
    /// faces the wall and leans back), and forward into a run along it. The legs are not in the key: they are IK on the wall
    /// (<see cref="ClaimWallLimbs"/>), so the body reads as running on the wall, not walking beside it at a tilt.
    /// </summary>
    private void LeanOffWall(Entity rig, Entity rootBone, in CombatMovementComponent move, in PoseEvaluationEvent ev, float weight, bool record)
    {
        if (!_wall.TryGetValue(rig, out var st) || !rig.Has<TransformComponent>()) return;
        Quaternion rigRot = rig.Get<TransformComponent>().Rotation;
        Vector3 n = Vector3.Transform(st.Normal, Quaternion.Inverse(rigRot));
        n.Y = 0f;
        if (n.LengthSquared() < 1e-6f) return;
        n = Vector3.Normalize(n);
        float k = Math.Clamp(move.WallVertical, 0f, 1f);
        float hip = HipHeight(rig, ev.WorkingBones);
        float lean = float.Lerp(WallSideLean, WallClimbLean, k) * weight;
        float forward = WallRunForwardLean * (1f - k) * weight;
        if (record) { LastWallLean = lean; LastWallWeight = weight; }
        const float deg = MathF.PI / 180f;
        // About up x n by +a the top turns toward n (away from the wall) and the feet toward the wall; about +X the top
        // turns toward +Z (forward).
        Vector3 axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, n));
        var rotation = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, forward * deg),
                                              Quaternion.CreateFromAxisAngle(axis, lean * deg));

        RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, rotation, new Vector3(0f, hip, 0f), Vector3.Zero);
    }

    /// <summary>
    /// The pelvis points along the run in the wall plane: on a diagonal run the body turns about the wall's normal so its
    /// forward follows the run up (or down) the wall, by less as the facing turns toward the wall (1 - WallVertical; going
    /// straight up it faces the wall and the climb lean takes over). Sprung on the wall. Off the wall it is held, not
    /// righted toward the direction of travel, until the feet land (then it eases back out).
    /// </summary>
    private void PitchAlongWall(Entity rig, Entity rootBone, in CombatMovementComponent move, in PoseEvaluationEvent ev, bool record)
    {
        const float deg = MathF.PI / 180f;
        bool on = move.Mode == MovementMode.WallRun && move.WallNormal.LengthSquared() > 0.5f;
        if (!on && !_wallPitch.ContainsKey(rig)) { if (move.PlayerControlled && record) LastWallPitch = 0f; return; }
        if (!rig.Has<TransformComponent>()) return;
        Quaternion rigRot = rig.Get<TransformComponent>().Rotation;
        var st = _wallPitch.TryGetValue(rig, out var prev) ? prev : (0f, 0f, move.WallNormal);
        float pa = st.Item1, pv = st.Item2;
        Vector3 normal = on ? move.WallNormal : st.Item3;
        float dt = MathF.Max(0f, ev.DeltaTime);
        if (on)
        {
            Vector3 vWorld = move.Velocity - normal * Vector3.Dot(move.Velocity, normal);
            Vector3 vBody = Vector3.Transform(vWorld, Quaternion.Inverse(rigRot));
            float alongSpeed = MathF.Sqrt(vBody.X * vBody.X + vBody.Z * vBody.Z);
            float side = 1f - Math.Clamp(move.WallVertical, 0f, 1f);
            float want = alongSpeed > 0.3f ? Math.Clamp(MathF.Atan2(vBody.Y, alongSpeed) / deg, -WallRunPitchMax, WallRunPitchMax) * side : 0f;
            SpringDamper.Step(ref pa, ref pv, want, 3f, 0.9f, dt);
        }
        else if (!move.Grounded && move.Mode == MovementMode.Airborne)
            pv *= MathF.Exp(-8f * dt); // held: no righting in the air, just the spring's motion dying away
        else
            SpringDamper.Step(ref pa, ref pv, 0f, 2.5f, 1f, dt);
        pa += !on && !move.Grounded && move.Mode == MovementMode.Airborne ? pv * dt : 0f;
        if (!on && MathF.Abs(pa) < 0.05f && MathF.Abs(pv) < 0.05f) { _wallPitch.Remove(rig); if (move.PlayerControlled && record) LastWallPitch = 0f; return; }
        _wallPitch[rig] = (pa, pv, normal);
        if (_wallPitch.Count > 512) _wallPitch.Clear();
        if (record) LastWallPitch = pa;
        Vector3 n = Vector3.Transform(normal, Quaternion.Inverse(rigRot));
        n.Y = 0f;
        if (n.LengthSquared() < 1e-6f || MathF.Abs(pa) < 0.01f) return;
        n = Vector3.Normalize(n);
        // About the wall normal: pick the sign that turns forward (+Z) toward up (+Y) for a positive angle.
        Vector3 axis = Vector3.Dot(Vector3.Cross(n, Vector3.UnitZ), Vector3.UnitY) >= 0f ? n : -n;
        float hip = HipHeight(rig, ev.WorkingBones);
        RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, Quaternion.CreateFromAxisAngle(axis, pa * deg), new Vector3(0f, hip, 0f), Vector3.Zero);
    }

    /// <summary>Jump lean: most the body leans into the travel at take-off and back at the end of a jump (degrees).</summary>
    public float JumpLeanMax = 14f;
    /// <summary>Last frame's jump lean (degrees, + = forward into the travel) (tests, debug).</summary>
    public float LastJumpLean { get; private set; }
    private readonly Dictionary<Entity, (float Angle, float Velocity)> _jumpLean = new();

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
        if (_jumpLean.Count > 512) _jumpLean.Clear();
        float angle = a * Math.Clamp(air, 0f, 1f);
        if (record) LastJumpLean = angle;
        if (MathF.Abs(angle) < 0.01f) return;
        // About up x dir by +a the top turns toward dir (forward into the travel).
        Vector3 axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, dir));
        float hip = HipHeight(rig, ev.WorkingBones);
        RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, Quaternion.CreateFromAxisAngle(axis, angle * deg), new Vector3(0f, hip, 0f), Vector3.Zero);
    }

    /// <summary>
    /// Wall-run limbs (secondary IK on the wall). The feet are claimed and run on the face: a surveyor wheel along the run's
    /// direction in the wall plane (along it, up it, or diagonally), landing below the hips; planted while the body passes
    /// over them, then swinging off the face and ahead. The hands keep the run key's arm pump, except that a hand the key
    /// would put into the wall is claimed and pushed back out to <see cref="WallHandClearance"/>. The claims blend with the
    /// lean spring, so the limbs come off the wall smoothly when the run ends.
    /// </summary>
    private void ClaimWallLimbs(Entity rig, in CombatMovementComponent move, List<FabrikChainSpec> chains)
    {
        if (!_wall.TryGetValue(rig, out var st) || (st.Weight <= 0.02f && move.Mode != MovementMode.WallRun) || !rig.Has<TransformComponent>()) return;
        var bones = Bones(rig);
        if (!bones.TryGetValue("hips", out var hipsBone) || !SkeletonHierarchy.IsAlive(hipsBone)) return;
        float w = Math.Clamp(st.Weight, 0f, 1f);
        Vector3 n = Vector3.Normalize(st.Normal);
        var rt = rig.Get<TransformComponent>();
        Vector3 up = Vector3.Transform(Vector3.UnitY, rt.Rotation);
        Vector3 bodyLeft = Vector3.Transform(Vector3.UnitX, rt.Rotation);
        Vector3D<double> hipsD = SkeletonHierarchy.ComputeWorldMatrix(hipsBone).GetTranslation();
        Vector3 hips = hipsD.ToFloat();
        // The face: straight out from the hips (it may have ended a little below or past them; keep the last distance).
        float dist = Core.WorldQuery.RaycastWorld(hips, -n, 2f, out var hit) && Vector3.Dot(hit.Normal, n) > 0.8f ? hit.Distance : st.Distance;
        Vector3D<double> facePoint = hipsD - (n * dist).ToDouble();

        // Run direction in the wall plane, and the plane's down and sideways directions.
        Vector3 vel = move.Velocity - n * Vector3.Dot(move.Velocity, n);
        Vector3 down = -up - n * Vector3.Dot(-up, n);
        down = down.LengthSquared() > 1e-6f ? Vector3.Normalize(down) : -up;
        Vector3 runDir = vel.LengthSquared() > 0.04f ? Vector3.Normalize(vel) : -down;
        Vector3 lateral = bodyLeft - n * Vector3.Dot(bodyLeft, n);
        lateral = lateral.LengthSquared() > 0.01f ? lateral : Vector3.Zero;

        float speed = vel.Length();
        // The wall gait (shared with the movement, which turns the run cycle at the same cadence): long steps at speed.
        float stride = Asswipe.Shared.Movement.WallGait.Step(speed, WallStride);
        float cycle = 2f * stride;
        // The phase: the run cycle's own, so the feet land in time with the keys' arm pump (stance is [0, 0.5) for both);
        // without a locomotion component, the distance run on the wall.
        bool locoPhase = rig.Has<ProceduralLocomotionComponent>() && rig.Get<ProceduralLocomotionComponent>().CycleLengthOverride > 0f;
        float basePhase = locoPhase ? rig.Get<ProceduralLocomotionComponent>().CurrentPhase : _wallTravel.GetValueOrDefault(rig) / cycle;
        Vector3D<double> Foot(float side, float phaseOffset)
        {
            float phase = Wrap01(basePhase + phaseOffset);
            float along, lift = 0f;
            if (phase < 0.5f) along = float.Lerp(stride * 0.5f, -stride * 0.5f, phase / 0.5f); // planted: the body passes over
            else
            {
                float u = (phase - 0.5f) / 0.5f;
                float e = u * u * u * (u * (u * 6f - 15f) + 10f);
                along = float.Lerp(-stride * 0.5f, stride * 0.5f, e);
                lift = MathF.Sin(u * MathF.PI) * WallFootLift;
            }
            Vector3 onFace = down * WallFootDrop + runDir * along + lateral * (side * 0.09f);
            return facePoint + (onFace + n * (WallFootThickness + lift)).ToDouble();
        }

        var footL = Foot(1f, 0f);
        var footR = Foot(-1f, 0.5f);
        float handGap = float.MaxValue;
        bool onWall = move.Mode == MovementMode.WallRun;
        for (int i = 0; i < chains.Count; i++)
        {
            var spec = chains[i];
            if (!bones.TryGetValue(spec.EndEffectorBone ?? "", out var effector) || !SkeletonHierarchy.IsAlive(effector)) continue;
            var posed = SkeletonHierarchy.ComputeWorldMatrix(effector).GetTranslation();
            Vector3D<double> target;
            switch (spec.EndEffectorBone)
            {
                case "foot.L":
                case "foot.R":
                {
                    target = posed + ((spec.EndEffectorBone == "foot.L" ? footL : footR) - posed) * w;
                    // Blending on or off, the lean can put the keyed foot past the face: never aim the foot into the wall.
                    float gap = Vector3.Dot((target - facePoint).ToFloat(), n);
                    if (gap < WallFootThickness) target += (n * (WallFootThickness - gap)).ToDouble();
                    break;
                }
                case "hand.L":
                case "hand.R":
                {
                    // Out of the wall: never nearer the face than the clearance.
                    float gap = Vector3.Dot((posed - facePoint).ToFloat(), n);
                    if (onWall) handGap = MathF.Min(handGap, gap);
                    float pushOut = WallHandClearance - gap;
                    if (pushOut <= -0.04f) continue; // well clear: the key keeps it
                    target = posed + (n * MathF.Max(0f, pushOut)).ToDouble();
                    break;
                }
                default: continue;
            }
            spec.TargetPosition = target;
            spec.HasTargetRotation = false;
            spec.TargetIsSocket = false;
            spec.Claimed = true;
            chains[i] = spec;
        }
        if (move.PlayerControlled && onWall)
        {
            float footGap = MathF.Min(Vector3.Dot((footL - facePoint).ToFloat(), n), Vector3.Dot((footR - facePoint).ToFloat(), n));
            LastWallLimbs = (footL.ToFloat(), footR.ToFloat(), footGap, handGap == float.MaxValue ? 1f : handGap);
        }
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
    private readonly Dictionary<Entity, List<(Vector3D<double> Point, Vector3 Normal)>> _nearWalls = new();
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
        if (_nearWalls.Count > 512) { _nearWalls.Clear(); _nearWalls[rig] = list; }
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
