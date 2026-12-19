using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

public sealed class AttackDefinition
{
    public string Name = "Attack";
    public float Windup = 0.12f;
    public float Active = 0.1f;
    public float Recovery = 0.25f;
    /// <summary>Multiplies the weapon's swing speed (momentum and energy).</summary>
    public float SpeedScale = 1f;
    public float DamageScale = 1f;
    /// <summary>The wound this attack leaves (a sword's thrust: Piercing); unset: the weapon's.</summary>
    public WoundKind? Wound;
    public AttackHeight Height = AttackHeight.Mid;
    /// <summary>
    /// The vital spot the strike's limb is aimed at with IK (CombatActionSystem's strike targeting): Jaw, Temple, Nose,
    /// SolarPlexus, Liver, Ribs, Kidney, Groin, Thigh or Knee. Unset: by <see cref="Height"/> (High the jaw, Mid the solar
    /// plexus, Low the liver for a hand and the thigh for a foot). "None" keeps the pose's own line.
    /// </summary>
    public string? Aim;

    /// <summary>
    /// The limb that lands the blow. During the active window the hit sweep follows this limb (from its shoulder or hip
    /// out to its hand or foot, plus the weapon's length past the hand) instead of a straight cast in front of the chest.
    /// </summary>
    public AttackLimb Limb = AttackLimb.HandR;

    /// <summary>Arm, spine and head override (bones above the hips). Leave out to keep the locomotion's upper body.</summary>
    public AttackPoseOverride? Upper;
    /// <summary>Leg override (thighs, shins, feet). Leave out to keep the locomotion's legs, so the attack can be thrown on the move.</summary>
    public AttackPoseOverride? Lower;

    /// <summary>
    /// A pose chain: the attack plays these poses in order, each blending in from the one before over its own
    /// <see cref="AttackPoseStep.Duration"/> (for example 1.0 s from pose 1 to pose 2, then 0.2 s from pose 2 to pose 3).
    /// Steps marked <see cref="AttackPoseStep.Strike"/> form the active (hit) window: the steps before them are the
    /// windup, the steps after them plus <see cref="Return"/> are the recovery. When set, the chain replaces
    /// <see cref="Windup"/>/<see cref="Active"/>/<see cref="Recovery"/> and the <see cref="Upper"/>/<see cref="Lower"/> overrides.
    /// </summary>
    public List<AttackPoseStep> Steps = new();
    /// <summary>Seconds to blend from the chain's last pose back to locomotion.</summary>
    public float Return = 0.25f;
    /// <summary>Plays the whole chain faster (above 1) or slower (below 1).</summary>
    public float TimeScale = 1f;

    public bool HasChain => Steps is { Count: > 0 };

    // ------------------------------------------------------------------------------------------------ move map
    /// <summary>A starting move: picked from the guard stance (no move running).</summary>
    public bool Start;
    /// <summary>The button that picks it (move map only: in a pose graph the stage decides, heavy for a windup and light
    /// for a strike).</summary>
    public MoveInput Input = MoveInput.Light;
    /// <summary>The direction to hold (Any = whatever is held).</summary>
    public MoveDirection Direction = MoveDirection.Any;
    /// <summary>Moves this one connects to: pressing during it picks among these.</summary>
    public List<string> Next = new();
    /// <summary>Range window to the opponent (m, centre to centre). With one, the move is preferred whenever the opponent is
    /// in the window, whichever button is pressed (the kick for an opponent out of punching range).</summary>
    public float MinRange = 0f;
    public float MaxRange = 0f;
    /// <summary>How hard the move drives into a guard (times the attacker's strength factor).</summary>
    public float Power = 1f;
    /// <summary>The zone of this weapon the move strikes with (an edge for a slash, the point for a thrust, the flat); unset:
    /// by the weapon's kind and the move's name (a thrust is the point).</summary>
    public ZoneKind? Zone;

    public bool HasRange => MaxRange > 0f;

    /// <summary>Where in the move graph the move sits: a starter from the guard, a variation of the move before it (the
    /// short list right after a move), or a chain attack (the longer list after a variation). The links a move offers are
    /// its <see cref="Next"/> list; the tiers only say what kind of list that is (see CombatActionSystem.Moves).</summary>
    public MoveTier Tier = MoveTier.Auto;

    /// <summary>Share of the whole body's mass behind the blow at contact (0..1; less than 0: by the limb, a punch about
    /// 0.04, a kick 0.03). The limb's own mass is added from the ragdoll profile.</summary>
    public float BodyShare = -1f;

    // ------------------------------------------------------------------------------------------------ pose graph node
    /// <summary>Pose graph: the pose this node is. A pose is a full-body pose: it drives the upper body, hips and legs.</summary>
    public ProtoId<PosePrototype> Pose = default;
    /// <summary>Whether the node's pose takes the legs (always: every pose is full-body).</summary>
    [YamlIgnore] public bool HasLegs => Pose.IsValid;
    /// <summary>The pose that drives the legs: the node's own pose.</summary>
    [YamlIgnore] public ProtoId<PosePrototype> LegsPose => Pose;
    /// <summary>Pose graph: what the pose is (Guard, Windup, Strike or Recovery). A graph can have several guards: each has
    /// its own pool, and a fighter starts in one at random.</summary>
    public PoseStage Stage = PoseStage.Strike;
    /// <summary>Pose graph: seconds (at agility 1001) to move into this pose from wherever the fighter is.</summary>
    public float Time = 0.15f;
    /// <summary>The least time (s) a transition into this pose can take, however large the speed modifier.</summary>
    public float MinTime = 0.05f;
    /// <summary>Pose graph: per-target transition times out of this pose (overrides the target's <see cref="Time"/>).</summary>
    public Dictionary<string, float>? Times;
    /// <summary>Pose graph: seconds a strike (or recovery pose) is held once reached before it moves on.</summary>
    public float Hold = 0.06f;
    /// <summary>Pose graph: where a strike goes when nothing more is pressed. The default, "Guard", is back to the guard the
    /// fighter is in; another guard's name moves the fighter into that guard.</summary>
    public string ReturnTo = "Guard";

    /// <summary>What the move does: a strike, or one of the clinch's grips, shoves and trips (ClinchSystem).</summary>
    public MoveKind Kind = MoveKind.Strike;
    /// <summary>Only from the clinch (close quarters): knees, elbows, grips, shoves, trips. Other moves are not offered
    /// while clinched, and these are not offered outside it.</summary>
    public bool Clinch;
    /// <summary>Block node: which way this block turns a blow's weapon (aside, up, down or around).</summary>
    public ParryDeflect Deflect = ParryDeflect.Aside;
    /// <summary>A grip's socket on the opponent (ClinchProfile sockets: Collar, ShoulderL, WristR, HipL, ...).</summary>
    public string Socket = string.Empty;
    /// <summary>A trip or pull's push on the opponent's balance (m/s of the centre of mass), and a shove's on both.</summary>
    public float BalancePush = 0f;
}

