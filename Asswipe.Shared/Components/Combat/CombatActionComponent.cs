using Silk.NET.Maths;
using YamlDotNet.Serialization;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Combat;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Attack, throw, swap and guard state (<c>- type: CombatAction</c>), shared by the player and enemies.
/// CombatActionSystem runs it; DamageSystem reads the guard, duck and stagger when this character is hit.
/// </summary>
public struct CombatActionComponent : IComponent
{
    /// <summary>Seconds of stagger after a parry or a guard break.</summary>
    public float StaggerTime;
    /// <summary>Seconds after an attack's recovery starts in which the next combo input chains.</summary>
    public float ChainWindow;

    [YamlIgnore] public CombatActionIntent Intent;
    [YamlIgnore] public CombatActionState State;
    [YamlIgnore] public float StateTime;
    [YamlIgnore] public float StateLength;
    [YamlIgnore] public int ComboIndex;
    [YamlIgnore] public bool HeavyAttack;
    [YamlIgnore] public bool ChainQueued;
    [YamlIgnore] public bool ThrowQueued;
    /// <summary>The last press has to stay held to go through (<see cref="CombatActionIntent.HoldToStrike"/>).</summary>
    [YamlIgnore] public bool HoldToStrike;
    /// <summary>The recovery is a feint going back to the guard, and how far out (0..1) the pose was when it was pulled back.</summary>
    [YamlIgnore] public bool Feinting;
    [YamlIgnore] public float FeintReach;
    [YamlIgnore] public bool Blocking;
    [YamlIgnore] public float BlockTime;
    [YamlIgnore] public bool Ducking;
    [YamlIgnore] public int SwapTarget;
    [YamlIgnore] public Entity SwapFromItem, SwapToItem;
    [YamlIgnore] public float FireCooldown;
    [YamlIgnore] public float DrawAmount;
    /// <summary>Entities already hit by the current swing (one hit per target per swing).</summary>
    [YamlIgnore] public List<Entity>? HitThisSwing;
    /// <summary>Combo/chain counter for the last finished chain (UI, tests).</summary>
    [YamlIgnore] public int ChainCount;
    /// <summary>The guard coming up, 0..1 (at the defender's agility); a block counts only once it is up.</summary>
    [YamlIgnore] public float GuardRaise;
    /// <summary>Move-map input pressed during a move, picked from its links when it can chain.</summary>
    [YamlIgnore] public MoveInput QueuedInput;
    [YamlIgnore] public MoveDirection QueuedDirection;
    [YamlIgnore] public AttackHeight? QueuedHeight;
    /// <summary>The vital spot the current strike was matched to (the one nearest a strike point when it was thrown), and
    /// that point's band. Null: the strike aims at its own spot.</summary>
    [YamlIgnore] public string? AutoSpot;
    [YamlIgnore] public AttackHeight AutoBand;
    /// <summary>Who the current move was thrown at (the nearest opponent when it started; Null when nobody).</summary>
    [YamlIgnore] public Entity StrikeTarget;
    /// <summary>Set by ClinchSystem: who the fighter holds or is held by (clinch moves are offered then, and only then).</summary>
    [YamlIgnore] public Entity ClinchWith;
    /// <summary>The attack signal last received (CombatActionSystem): who is striking, with which move, and the seconds
    /// left until it lands when it was sent; and how old the signal is now.</summary>
    [YamlIgnore] public Entity SignalFrom;
    [YamlIgnore] public int SignalMove;
    [YamlIgnore] public float SignalEta;
    [YamlIgnore] public float SignalAge;
    /// <summary>Speed multiplier of the actions (agility), refreshed each frame.</summary>
    [YamlIgnore] public float Speed;

    /// <summary>
    /// Defend on its own when a blow comes in and the character is not busy attacking: a limb moves to intercept the
    /// striking limb (an arm into the punch's path, the knee up into a kick) or the body slips or leans out of its line.
    /// </summary>
    public bool AutoDefend;
    /// <summary>Seconds (at agility 1001) between a blow starting and the auto-defence reacting.</summary>
    public float DefendReaction;
    /// <summary>The auto-defence running: what it does, who from, toward which side (+1 = the character's left), and how
    /// far in it is (0..1, sprung).</summary>
    [YamlIgnore] public AutoDefense Defense;
    [YamlIgnore] public Entity DefendFrom;
    [YamlIgnore] public float DefendSide;
    [YamlIgnore] public float DefendWeight;
    [YamlIgnore] public float DefendVelocity;
    [YamlIgnore] public float DefendTimer;
    /// <summary>The incoming blow's line (world): a point on it at the striking limb's height and its direction.</summary>
    [YamlIgnore] public Silk.NET.Maths.Vector3D<double> DefendPoint;
    [YamlIgnore] public System.Numerics.Vector3 DefendDirection;
    /// <summary>Where a guarding weapon's blade points while it crosses the blow out in front (unit; zero: no weapon crossing).</summary>
    [YamlIgnore] public System.Numerics.Vector3 DefendBlade;
    /// <summary>A press waiting for the current move to finish (queued input), and whether it is the heavy button.</summary>
    [YamlIgnore] public bool QueuedStart;
    /// <summary>
    /// How fast the strike runs on after meeting a block (1 = as thrown): a blow slowed by the guard carries on at what is
    /// left of its speed. Reset when a move starts.
    /// </summary>
    [YamlIgnore] public float StrikeRate;
    /// <summary>
    /// Strike targeting: where the striking fist or foot is moved to (world offset from where the strike pose puts it at
    /// full extension) so it lands on the vital spot it is after (<see cref="AimBone"/> on <see cref="StrikeTarget"/>), and
    /// how much of it is in (0..1; it eases in over the windup and is held once the blow is out).
    /// </summary>
    [YamlIgnore] public System.Numerics.Vector3 AimOffset;
    /// <summary>Strike targeting of a strike pose (its <c>strike</c> limbs): the opponent's vital spot (world) the limbs
    /// converge on, each at its own offset (see <see cref="AimWeight"/>), and whether it is in use for this blow.</summary>
    [YamlIgnore] public Silk.NET.Maths.Vector3D<double> AimPoint;
    [YamlIgnore] public bool PoseAim;
    /// <summary>The fighter's replicated random stream: moves are drawn from it, so every machine with the same seed picks
    /// the same (the server sets <see cref="Asswipe.Shared.Combat.SharedRandom.Seed"/>; 0 until seeded).</summary>
    [YamlIgnore] public SharedRandom Random;
    /// <summary>The attack/defense roll made when the current strike launched: whether it was rolled, against whom, whether the blow lands, margin, and outcome.</summary>
    [YamlIgnore] public bool StrikeRolled, StrikeLands;
    [YamlIgnore] public int StrikeMargin;
    [YamlIgnore] public Asswipe.Shared.Combat.RollOutcome StrikeOutcome;
    [YamlIgnore] public float GuardError;
    [YamlIgnore] public Entity StrikeDefender;
    public readonly bool WonAgainst(Entity target) =>
        State == CombatActionState.Active && StrikeRolled && StrikeLands && StrikeDefender == target;
    [YamlIgnore] public float AimWeight;
    [YamlIgnore] public string? AimBone;
    /// <summary>The spot (world) the current blow is aiming at, valid while <see cref="AimBone"/> is set (debug overlay).</summary>
    [YamlIgnore] public Silk.NET.Maths.Vector3D<double> AimVital;
    /// <summary>Pose graph: the pose node the fighter is coming from and the one it is moving to (or is at), as indices
    /// into the weapon's graph (-1: the guard).</summary>
    [YamlIgnore] public int PoseFrom;
    [YamlIgnore] public int PoseTo;
    /// <summary>Seconds left in which this fighter can't start or queue a blow: its last blow was blocked, so it can't
    /// cancel the defender's block with another strike (CombatActionSystem's block lockout).</summary>
    [YamlIgnore] public float BlockedLockout;
    /// <summary>Pose graph: the guard this fighter is in (index into the weapon's graph; -1 until one is picked at random),
    /// and the weapon it was picked for (a new weapon picks again).</summary>
    [YamlIgnore] public int GuardPose;
    [YamlIgnore] public string? GuardWeapon;
    /// <summary>The pose of that guard (the stance animation holds it), null for the default guard key.</summary>
    [YamlIgnore] public string? GuardPoseId;
    /// <summary>The legs pose of the guard the fighter is in (the weapon graph's guard node), if it has one.</summary>
    [YamlIgnore] public string? GuardLegsId;
    /// <summary>The counter window: seconds left in which a press, during the bind or the block that just stopped
    /// <see cref="CounterFrom"/>'s blow, throws a counter with the free hand (<see cref="CounterHand"/>), and the
    /// attacker's bone that blow was thrown with (the limb a light counter goes for).</summary>
    [YamlIgnore] public float CounterWindow;
    [YamlIgnore] public Entity CounterFrom;
    [YamlIgnore] public AttackLimb CounterHand;
    [YamlIgnore] public string? CounterLimbBone;
    /// <summary>The vital spot (or bone) the current blow aims at instead of its own <c>aim</c> (a counter at a limb).</summary>
    [YamlIgnore] public string? AimOverride;
    /// <summary>The current blow is a counter (thrown from a bind or block).</summary>
    [YamlIgnore] public bool Countering;
    /// <summary>
    /// Freeze this blow at the last tracked vital point when the defender evades, or at the initial
    /// point for attackers explicitly configured to lock on move start.
    /// </summary>
    [YamlIgnore] public bool AimLocked;
    [YamlIgnore] public Silk.NET.Maths.Vector3D<double> AimLockPoint;
    /// <summary>The block pose the defence picked from the weapon's graph for the blow coming in (index into the graph,
    /// -1: none, or a graph without blocks), and its pose (null when it has none: the limb is placed by IK alone).</summary>
    [YamlIgnore] public int BlockPose;
    [YamlIgnore] public string? BlockPoseId;

    public CombatActionComponent()
    {
        StaggerTime = 0.7f;
        ChainWindow = 0.3f;
        Intent = default;
        State = CombatActionState.Idle;
        StateTime = 0f; StateLength = 0f; ComboIndex = 0; HeavyAttack = false; ChainQueued = false; ThrowQueued = false;
        Blocking = false; BlockTime = 0f; Ducking = false; SwapTarget = -1; FireCooldown = 0f; DrawAmount = 0f;
        HitThisSwing = null; ChainCount = 0;
        HoldToStrike = false; Feinting = false; FeintReach = 0f;
        GuardRaise = 0f; QueuedInput = default; QueuedDirection = default; QueuedHeight = null; AutoSpot = null;
        Speed = 1f;
        AutoDefend = true; DefendReaction = 0.06f; Defense = AutoDefense.None; DefendFrom = Entity.Null; DefendSide = 0f;
        DefendWeight = 0f; DefendVelocity = 0f; DefendTimer = -1f; DefendPoint = default; DefendDirection = default; DefendBlade = default; QueuedStart = false;
        StrikeRate = 1f; AimOffset = default; AimWeight = 0f; AimBone = null; PoseFrom = -1; PoseTo = -1;
        GuardPose = -1; GuardWeapon = null; GuardPoseId = null; GuardLegsId = null; BlockedLockout = 0f; CounterWindow = 0f; CounterFrom = Entity.Null; CounterHand = default; CounterLimbBone = null; AimOverride = null; Countering = false;
        AimLocked = false; AimLockPoint = default; BlockPose = -1; BlockPoseId = null;
    }

    public readonly bool Staggered => State == CombatActionState.Staggered;
    public readonly bool Busy => State is not (CombatActionState.Idle or CombatActionState.Drawing);
}


