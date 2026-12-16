using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Strike targeting. Every strike solves toward a vital spot on the opponent instead of wherever its pose happens to put
/// the fist or foot: the move names the spot (<see cref="AttackDefinition.Aim"/>: the jaw, the solar plexus, the liver, a
/// thigh...) or takes one by its height. Through the windup the spot is tracked on the opponent's moving body, and the gap
/// between it and where the strike pose puts the limb at full extension becomes an IK offset
/// (<see cref="CombatActionComponent.AimOffset"/>, in the attacker's own frame). AttackAnimationSystem adds it to the
/// striking limb's IK target in step with the strike, so the windup looks as authored and the blow bends onto the spot as
/// it goes out; the hit sweep follows the same shifted limb. Once the blow is out the aim is committed (the offset stops
/// tracking), so a defender who moves still makes it miss. With <see cref="StrikeLock"/> (the default) the spot itself is
/// fixed in the world when the move starts: the windup bends the limb onto that point, not onto the opponent's body as it
/// moves, so a strike never tracks its target. The offset is kept within <see cref="MaxAimShift"/> and the
/// limb's reach.
/// </summary>
public sealed partial class CombatActionSystem
{
    /// <summary>Strike targeting on (off: strikes go where their poses put them).</summary>
    public bool StrikeTargeting = true;
    /// <summary>How far along a limb bone (m) a blow aimed at the limb lands.</summary>
    public float LimbAimAlong = 0.12f;
    /// <summary>Most (m) the aim moves the striking fist or foot off the pose's own line.</summary>
    public float MaxAimShift = 0.35f;
    /// <summary>How far past the limb's posed length (share) the aim may reach.</summary>
    public float AimReachSlack = 1.05f;

    /// <summary>Strikes lock the spot they go for in world space when they start (off: the aim follows the opponent through
    /// the windup).</summary>
    public bool StrikeLock = true;
    /// <summary>Last strike lock (tests, debug): attacker, the spot's name and the world point it was locked at.</summary>
    public (Entity Attacker, string Spot, Vector3D<double> Point) LastLock { get; private set; }

    /// <summary>Last aim (tests, debug): attacker, the spot's name, its world point and the posed tip it bent from.</summary>
    public (Entity Attacker, string Spot, Vector3D<double> Point, Vector3D<double> PosedTip) LastAim { get; private set; }

    private readonly Dictionary<string, Entity> _aimBones = new(StringComparer.Ordinal);

    /// <summary>The vital spot a move is after (by name or by its height and limb).</summary>
    public static string AimSpot(AttackDefinition atk)
    {
        if (!string.IsNullOrEmpty(atk.Aim)) return atk.Aim!;
        bool leg = LegLimb(atk.Limb);
        return atk.Height switch
        {
            AttackHeight.High => leg ? "Temple" : "Jaw",
            AttackHeight.Low => leg ? "Thigh" : "Liver",
            _ => leg ? "Ribs" : "SolarPlexus",
        };
    }

    /// <summary>
    /// Where a named vital spot is on <paramref name="target"/> (world), for a blow from <paramref name="atk"/>'s limb (a
    /// hook from the right hand finds the left temple, a right round kick the left thigh). False if the rig lacks the bone.
    /// </summary>
    public bool TryVitalPoint(Entity target, string spot, AttackDefinition atk, out Vector3D<double> point)
    {
        point = default;
        if (!SkeletonHierarchy.IsAlive(target) || !target.Has<TransformComponent>()) return false;
        _aimBones.Clear();
        SkeletonHierarchy.BuildBoneNameMap(target, _aimBones);
        // The side of the target the limb comes round to: the attacker's right meets the target's left (+X, its left).
        float side = LeftLimb(atk.Limb) ? -1f : 1f;
        string sideTag = side > 0f ? ".L" : ".R";
        (string Bone, Vector3 Local) at = spot switch
        {
            "Jaw" => ("head", new Vector3(0f, 0.02f, 0.07f)),
            "Temple" => ("head", new Vector3(side * 0.07f, 0.09f, 0.02f)),
            "Nose" => ("head", new Vector3(0f, 0.07f, 0.09f)),
            "SolarPlexus" => ("chest", new Vector3(0f, 0f, 0.1f)),
            "Liver" => ("spine", new Vector3(-0.09f, 0.06f, 0.07f)),
            "Ribs" => ("chest", new Vector3(side * 0.13f, -0.06f, 0.03f)),
            "Kidney" => ("spine", new Vector3(side * 0.1f, 0.05f, -0.06f)),
            "Groin" => ("hips", new Vector3(0f, -0.08f, 0.08f)),
            "Thigh" => ("thigh" + sideTag, Vector3.Zero),
            "Knee" => ("shin" + sideTag, new Vector3(0f, 0f, 0.05f)),
            _ => (string.Empty, Vector3.Zero),
        };
        // A bone by name (a counter at the arm that threw the blow): halfway along it.
        if (at.Bone.Length == 0 && spot.Contains('.') && _aimBones.TryGetValue(spot, out var limbBone) && SkeletonHierarchy.IsAlive(limbBone))
        {
            var world = SkeletonHierarchy.ComputeWorldMatrix(limbBone);
            var boneRot = BoneColliderMath.ExtractRotation(world);
            point = world.GetTranslation() + Vector3.Transform(new Vector3(0f, LimbAimAlong, 0f), boneRot).ToDouble();
            return double.IsFinite(point.X + point.Y + point.Z);
        }
        if (at.Bone.Length == 0 || !_aimBones.TryGetValue(at.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone)) return false;
        var rot = target.Get<TransformComponent>().Rotation;
        var origin = SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation();
        if (spot == "Thigh" && _aimBones.TryGetValue("shin" + sideTag, out var knee) && SkeletonHierarchy.IsAlive(knee))
        {
            // Halfway down the thigh, on its outside.
            origin = (origin + SkeletonHierarchy.ComputeWorldMatrix(knee).GetTranslation()) * 0.5;
            at.Local = new Vector3(side * 0.07f, 0f, 0.02f);
        }
        point = origin + Vector3.Transform(at.Local, rot).ToDouble();
        return double.IsFinite(point.X + point.Y + point.Z);
    }

    /// <summary>
    /// Tracks the aim for a character's current move: through the windup the limb is bent onto the vital spot (locked where
    /// it was when the move started, see <see cref="StrikeLock"/>) and the offset eased
    /// in; once the blow is out it is held; between moves it lets go.
    /// </summary>
    /// <summary>Share of a direct strike's travel (no windup before it) over which it still finds its aim.</summary>
    public float DirectAimShare = 0.5f;

    private void StepAim(Entity e, ref CombatActionComponent a, CombatWeaponPrototype? w, float dt)
    {
        var atk = w != null && w.HasMoves ? CurrentAttack(w, a) : null;
        bool striking = a.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery or CombatActionState.Bound;
        Entity target = a.StrikeTarget;
        if (!StrikeTargeting || atk == null || !striking || atk.HasChain || atk.Kind != MoveKind.Strike || string.Equals(atk.Aim, "None", StringComparison.OrdinalIgnoreCase)
            || target == Entity.Null || !SkeletonHierarchy.IsAlive(target) || IsDown(target))
        {
            a.AimWeight = MathF.Max(0f, a.AimWeight - dt * 6f);
            if (a.AimWeight <= 0f) { a.AimOffset = Vector3.Zero; a.AimBone = null; a.PoseAim = false; }
            return;
        }
        // The line follows the target through the windup. A strike thrown straight from a pose (no windup in the pose
        // graph) aims over the first part of its own travel instead.
        bool direct = a.State == CombatActionState.Active && w!.IsPoseGraph && Node(w, a.PoseFrom) is not { Stage: PoseStage.Windup }
            && a.StateTime < a.StateLength * DirectAimShare;
        // A strike pose (captured in the Animation Editor) aims every limb it stores at the spot plus its offset.
        if (StepPoseAim(e, ref a, atk, target, direct, dt)) return;
        if (a.State != CombatActionState.Windup && !direct) return; // committed: the line no longer follows the target

        string spot = a.AimOverride ?? MatchedSpot(a, StrikeBand(atk)) ?? AimSpot(atk);
        // Strike lock: the spot is taken once, where it is when the move starts, and held there in the world. The limb
        // still bends onto it as the attacker's own body moves, but it no longer follows the opponent.
        Vector3D<double> vital = a.AimLockPoint;
        bool haveVital = a.AimLocked && StrikeLock;
        if (!haveVital)
        {
            haveVital = TryVitalPoint(target, spot, atk, out vital);
            if (haveVital && StrikeLock) { a.AimLocked = true; a.AimLockPoint = vital; LastLock = (e, spot, vital); }
        }
        if (!haveVital || !_attackAnim.TryStrikeLimb(e, atk, 1f, out var root, out var tip))
        {
            a.AimWeight = MathF.Max(0f, a.AimWeight - dt * 6f);
            return;
        }
        var t = e.Get<TransformComponent>();
        Vector3 facing = Facing(t);
        // The body still steps in before the blow lands (the active lunge, the rest of a kick's shuffle): aim from there.
        float still = MathF.Max(0f, atk.Lunge + a.LungeExtra) + MathF.Max(0f, a.Shuffle - a.ShuffleDone);
        Vector3 ahead = facing * still;
        Vector3 rootAt = (root - t.Position).ToFloat() + ahead;
        Vector3 tipAt = (tip - t.Position).ToFloat() + ahead;
        Vector3 want = (vital - t.Position).ToFloat();
        // Within the limb's reach from its shoulder or hip.
        float length = (tipAt - rootAt).Length() * AimReachSlack;
        Vector3 fromRoot = want - rootAt;
        if (fromRoot.Length() > length && fromRoot.LengthSquared() > 1e-8f) want = rootAt + Vector3.Normalize(fromRoot) * length;
        Vector3 shift = want - tipAt;
        if (shift.Length() > MaxAimShift) shift *= MaxAimShift / shift.Length();
        if (!float.IsFinite(shift.X + shift.Y + shift.Z)) return;
        // Kept in the attacker's own frame, so it travels with the lunge.
        a.AimOffset = Vector3.Transform(shift, Quaternion.Inverse(t.Rotation));
        a.AimBone = spot;
        float progress = a.StateLength > 1e-4f ? Math.Clamp(a.StateTime / (a.StateLength * (direct ? DirectAimShare : 1f)), 0f, 1f) : 1f;
        // A counter already knows where it is going (the opening is right there): fully aimed from the start.
        if (a.Countering) progress = 1f;
        a.AimWeight = MathF.Max(a.AimWeight, progress * progress * (3f - 2f * progress));
        LastAim = (e, spot, vital, tip + ahead.ToDouble());
    }

    /// <summary>
    /// Where a blow will go at full strike (world): the striking limb's shoulder or hip and its fist or foot, with the aim it
    /// is solving toward. Used by the defender to read the blow.
    /// </summary>
    public bool PredictStrike(Entity attacker, AttackDefinition atk, out Vector3D<double> root, out Vector3D<double> tip)
    {
        if (!_attackAnim.TryStrikeLimb(attacker, atk, 1f, out root, out tip)) return false;
        if (attacker.Has<CombatActionComponent>() && attacker.Has<TransformComponent>())
        {
            ref readonly var a = ref attacker.Get<CombatActionComponent>();
            var rot = attacker.Get<TransformComponent>().Rotation;
            // Use the full aim: the defender reads where the blow is going, not how far the attacker has bent it yet.
            if (a.AimBone != null && a.PoseAim && PoseStrikeOf(atk) is { } ps && ps.Effectors.FirstOrDefault(x => x.Bone == AttackAnimationSystem.EffectorBone(atk.Limb)) is { } fx)
                tip = PoseAimTarget(attacker, a, fx);
            else if (a.AimBone != null) tip += Vector3.Transform(a.AimOffset, rot).ToDouble();
        }
        return true;
    }

    /// <summary>The aim offset (world) to add to a striking limb at strike weight <paramref name="strike"/>.</summary>
    public static Vector3 AimShift(Entity rig, in CombatActionComponent a, float strike)
    {
        if (a.AimWeight <= 0f || !rig.Has<TransformComponent>()) return Vector3.Zero;
        return Vector3.Transform(a.AimOffset, rig.Get<TransformComponent>().Rotation) * (a.AimWeight * Math.Clamp(strike, 0f, 1.2f));
    }
}
