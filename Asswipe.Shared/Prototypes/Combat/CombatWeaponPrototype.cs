using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

public enum WeaponKind : byte
{
    Unarmed = 0,
    Blade,
    Blunt,
    Shield,
    Firearm,
    Bow,
    Throwable
}

/// <summary>
/// A weapon as the combat layer sees it (<c>- type: combatWeapon</c>): how it swings, what it throws, how it guards, and
/// for guns and bows which <see cref="AmmoPrototype"/> it fires. Every hit it makes goes through the shared
/// <see cref="DamageModel"/>, and its guard (or shield) is resolved through the same model when it is hit.
/// </summary>
public sealed class CombatWeaponPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public WeaponKind Kind = WeaponKind.Blade;

    /// <summary>Damage type of its melee hits (Blade, Blunt or Unarmed).</summary>
    public DamageType DamageType = DamageType.Blade;
    /// <summary>Effective striking mass (weapon plus arm) in kg.</summary>
    public float MassKg = 1.5f;
    /// <summary>Speed of the striking part at the moment of contact (m/s).</summary>
    public float SwingSpeed = 12f;
    /// <summary>The weapon's socket pair: the zone kinds that make contact (first: its blows, second: its thrusts). Damage comes
    /// from the socket type (<see cref="Asswipe.Shared.Combat.WeaponZones.DamageOf"/>). Empty: the defaults of its <see cref="Kind"/>.</summary>
    public List<ZoneKind> SocketPair = new();
    /// <summary>Scales the mass behind its melee blows (the striking limb's and body's effective mass): the force a hit
    /// lands with, and with it some of the damage. 1 = as measured from the body.</summary>
    public float StrikeMassScale = 1f;
    /// <summary>Scales the damage of its melee blows, apart from their force.</summary>
    public float DamageMultiplier = 1f;
    public float Sharpness = 0f;
    /// <summary>The wound this weapon leaves when it gets through (a spear: Piercing); unset: by <see cref="DamageType"/>.</summary>
    public WoundKind? Wound;
    /// <summary>Reach from the chest (m).</summary>
    public float Reach = 1.3f;
    /// <summary>Radius of its melee sweep (m): how thick the hit test around the weapon (or fist) is. 0 = the engine default
    /// (<c>CombatActionSystem.SweepRadius</c> armed, <c>UnarmedSweepRadius</c> bare-handed; console: <c>sweepradius</c>).
    /// Feet, elbows, knees and the head scale it as they do the unarmed default.</summary>
    public float SweepRadius = 0f;
    /// <summary>Needs both hands (bows, rifles, big hammers): the offhand shield is slung and does not guard.</summary>
    public bool TwoHanded;
    /// <summary>Seconds to put away the previous weapon and draw this one.</summary>
    public float DrawTime = 0.35f;

    /// <summary>Can be thrown (knives, axes, rocks, and any blade as a desperation throw). Throwing empties the slot.</summary>
    public bool Throwable;
    /// <summary>Release speed when thrown (m/s).</summary>
    public float ThrowSpeed = 16f;
    /// <summary>Copies carried for stackable throwables (throwing knives); 0 = the weapon itself.</summary>
    public int Count = 0;

    /// <summary>Guns and bows: round fired.</summary>
    public ProtoId<AmmoPrototype> Ammo = default;
    /// <summary>Optional firearm data (magazine, fire modes) shared with the weapon editor.</summary>
    public ProtoId<RangedWeaponPrototype> Ranged = default;
    public int MagazineSize = 0;
    public float FireInterval = 0.25f;
    public float ReloadTime = 1.4f;
    /// <summary>Bows: seconds of draw for full arrow speed (released early = slower arrow).</summary>
    public float DrawSeconds = 0.6f;

    /// <summary>Guard arc (degrees, total) in front of the character this weapon (or shield) can block.</summary>
    public float GuardArcDegrees = 100f;
    /// <summary>Share of a blocked melee hit's damage the guard absorbs (0..1).</summary>
    public float GuardAbsorb = 0.6f;
    /// <summary>Largest impulse (N*s) the guard holds; above it the guard breaks and the defender staggers.</summary>
    public float GuardStrength = 30f;
    /// <summary>Seconds after raising the guard in which a hit is parried (deflected back into the attacker).</summary>
    public float ParryWindow = 0.15f;
    /// <summary>Shield layers, outermost first: blocked bullets, arrows and blades are resolved against these first.</summary>
    public List<ArmorLayerDefinition> ShieldLayers = new();

    public bool IsRanged => Kind is WeaponKind.Firearm or WeaponKind.Bow;

    // ------------------------------------------------------------------------------------------------ move map
    /// <summary>
    /// The move map (no weapon uses it now: every melee weapon fights from its <see cref="PoseGraph"/>): pressing attack picks one of the
    /// <see cref="AttackDefinition.Start"/> moves by the input (light or heavy), the direction held and the range to the
    /// opponent; pressing again during a move picks from that move's <see cref="AttackDefinition.Next"/> links.
    /// </summary>
    public List<AttackDefinition> Moves = new();

    // ------------------------------------------------------------------------------------------------ synchronous guard
    /// <summary>Seconds for the guard to come up from the stance at agility 1001 (0 = instant). The guard only counts
    /// once it is up, so a slow defender can be too late.</summary>
    public float GuardRaiseTime = 0f;
    /// <summary>Strength the guard meets a blow with (times the defender's strength factor).</summary>
    public float GuardPower = 1f;

    // ------------------------------------------------------------------------------------------------ parry dynamics and zones
    /// <summary>
    /// The second-order dynamics that bring the weapon back on line after a parry knocks it (see <see cref="Asswipe.Shared.Combat.WeaponOffset"/>):
    /// frequency (Hz), damping ratio and response. 0 = derived from <see cref="MassKg"/> (a heavy weapon comes back slowly,
    /// and that is the opening) and 0.7. A small negative response dips the weapon against the motion of its pose.
    /// </summary>
    public float SpringFrequency = 0f;
    public float SpringDamping = 0f;
    public float SpringResponse = 0f;
    /// <summary>
    /// The zones of the weapon that make contact: edges cut, a point pierces, a flat or a fist bludgeons. Leave out for the
    /// defaults of its <see cref="Kind"/> (see <see cref="Asswipe.Shared.Combat.WeaponZones"/>).
    /// </summary>
    public List<WeaponZone> Zones = new();
    /// <summary>The zone this weapon parries with; unset: the edge of a blade, the flat of anything else, the forearm unarmed.</summary>
    public ZoneKind? ParryZone;

    // ------------------------------------------------------------------------------------------------ pose graph
    /// <summary>
    /// The combat pose graph, how every melee weapon fights (it replaces <see cref="Moves"/>): fighting is moving from pose
    /// to pose, never picking packed sequences. Each node is one pose (<see cref="AttackDefinition.Pose"/>, and <see cref="AttackDefinition.Legs"/>
    /// for the legs) with a <see cref="AttackDefinition.Stage"/> (Guard, Windup, Strike or Recovery) and a pool of poses it
    /// can go to next (<see cref="AttackDefinition.Next"/>). From the guard a press picks from the guard's pool; a windup
    /// carries on into the first strike in its pool; a strike that has landed holds for its
    /// <see cref="AttackDefinition.Hold"/>, then goes wherever the next press picks from its own (smaller) pool, or back to
    /// <see cref="AttackDefinition.ReturnTo"/> (the guard) when nothing is pressed. Every transition takes the target
    /// pose's <see cref="AttackDefinition.Time"/> (or the source's <see cref="AttackDefinition.Times"/> entry for it) at the
    /// fighter's agility. The pools are plain data, so a skill system can add or take away connections.
    /// <para>The buttons pick by stage: attack (light) picks a strike straight out of the pool, heavy picks a windup. A
    /// windup thrown from the guard is a heavy attack (more mass and drive behind it, see
    /// <see cref="IsHeavyStart"/>); a windup thrown on from a strike in a chain is not.</para>
    /// </summary>
    public List<AttackDefinition> PoseGraph = new();
    /// <summary>The shared <see cref="CombatGraphPrototype"/> this weapon's graph came from (empty when it lists its own).</summary>
    public string Graph = string.Empty;
    /// <summary>The flat penalty (zero or negative) a fighter takes on attack, defense and speed with this moveset until they are
    /// proficient in it. Set per moveset in the pose editor; a weapon that names a shared graph takes the graph's.</summary>
    public int MovesetPenalty;
    /// <summary>The moveset's name for proficiencies: its shared graph, else the weapon itself.</summary>
    public string MovesetId => string.IsNullOrEmpty(Graph) ? ID : Graph;

    public bool IsPoseGraph => PoseGraph is { Count: > 0 };

    /// <summary>The button that picks a pose graph node: heavy for a windup, light for a strike (move map: its own
    /// <see cref="AttackDefinition.Input"/>).</summary>
    public MoveInput InputOf(AttackDefinition node) =>
        IsPoseGraph ? (node.Stage == PoseStage.Windup ? MoveInput.Heavy : MoveInput.Light) : node.Input;

    /// <summary>Whether moving from <paramref name="from"/> into <paramref name="to"/> starts a heavy attack: a windup
    /// loaded from the guard.</summary>
    public static bool IsHeavyStart(AttackDefinition? from, AttackDefinition to) =>
        to.Stage == PoseStage.Windup && from is { Stage: PoseStage.Guard };

    private bool _graphResolved;

    /// <summary>
    /// Points <see cref="Moves"/> at the pose graph (so a move index is a node index) and works out each strike's windup,
    /// active and recovery times from the graph: its windup is the windup pose that leads into it (0 straight from a
    /// pool), its active window the move into it, its recovery the hold plus the way back to its return pose.
    /// </summary>
    public void ResolveGraph()
    {
        if (_graphResolved || !IsPoseGraph) return;
        _graphResolved = true;
        Moves = PoseGraph;
        foreach (var n in PoseGraph)
        {
            n.Start = false;
            if (n.Stage is PoseStage.Strike or PoseStage.Recovery)
            {
                n.Active = MathF.Max(0.02f, n.Time);
                n.Windup = 0f;
                var back = PoseNode(n.ReturnTo) ?? GuardNode;
                n.Recovery = MathF.Max(0.02f, n.Hold + (back != null ? EdgeTime(n, back) : 0.25f));
            }
            else if (n.Stage == PoseStage.Windup)
            {
                n.Windup = MathF.Max(0.02f, n.Time);
            }
        }
        foreach (var n in PoseGraph)
        {
            if (n.Stage != PoseStage.Windup) continue;
            var strike = AutoStrike(n);
            if (strike != null) strike.Windup = MathF.Max(strike.Windup, n.Windup);
        }
        foreach (var g in PoseGraph)
            if (g.Stage == PoseStage.Guard)
                foreach (var name in g.Next) if (PoseNode(name) is { } m) m.Start = true;
    }

    /// <summary>Works the derived timings out again after the pools or times were changed at runtime (the Pose Graph
    /// editor's connection edits, a skill system adding or taking away connections).</summary>
    public void InvalidateGraph()
    {
        _graphResolved = false;
        ResolveGraph();
    }

    /// <summary>The name a strike's <see cref="AttackDefinition.ReturnTo"/> has by default: back to whichever guard the
    /// fighter is in.</summary>
    public const string DefaultGuardName = "Guard";

    /// <summary>Every guard pose in the graph (indices). A fighter starts in one picked at random and stays in it until a
    /// strike's <see cref="AttackDefinition.ReturnTo"/> names another.</summary>
    public IEnumerable<int> GuardIndices()
    {
        for (int i = 0; i < PoseGraph.Count; i++) if (PoseGraph[i].Stage == PoseStage.Guard) yield return i;
    }

    /// <summary>Every block pose in the graph (indices).</summary>
    public IEnumerable<int> BlockIndices()
    {
        for (int i = 0; i < PoseGraph.Count; i++) if (PoseGraph[i].Stage == PoseStage.Block) yield return i;
    }

    public bool HasBlocks
    {
        get { foreach (var n in PoseGraph) if (n.Stage == PoseStage.Block) return true; return false; }
    }

    /// <summary>Where <paramref name="node"/> goes back to when nothing is pressed, for a fighter in
    /// <paramref name="currentGuard"/>: the guard it names, but the default (<see cref="DefaultGuardName"/>) or an unknown
    /// name is the fighter's own guard.</summary>
    public AttackDefinition? ReturnNode(AttackDefinition node, AttackDefinition? currentGuard)
    {
        var r = PoseNode(node.ReturnTo);
        if (currentGuard != null && (r == null || (r.Stage == PoseStage.Guard && node.ReturnTo == DefaultGuardName))) return currentGuard;
        return r ?? currentGuard ?? GuardNode;
    }

    /// <summary>The graph's first guard pose (the editor's stance, and the guard of a fighter not yet placed in one).</summary>
    public AttackDefinition? GuardNode
    {
        get { foreach (var n in PoseGraph) if (n.Stage == PoseStage.Guard) return n; return null; }
    }

    /// <summary>A pose node by name.</summary>
    public AttackDefinition? PoseNode(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        foreach (var n in PoseGraph) if (n.Name == name) return n;
        return null;
    }

    public int PoseIndex(string? name)
    {
        if (string.IsNullOrEmpty(name)) return -1;
        for (int i = 0; i < PoseGraph.Count; i++) if (PoseGraph[i].Name == name) return i;
        return -1;
    }

    /// <summary>Seconds (at agility 1001) to go from <paramref name="from"/> to <paramref name="to"/>: the source's
    /// <see cref="AttackDefinition.Times"/> entry for it, else the target's <see cref="AttackDefinition.Time"/>.</summary>
    public static float EdgeTime(AttackDefinition from, AttackDefinition to) =>
        from.Times != null && from.Times.TryGetValue(to.Name, out float t) ? t : to.Time;

    /// <summary>Seconds one point of speed modifier takes off (or, when negative, adds to) a pose transition.</summary>
    public const float SecondsPerSpeedPoint = 0.05f;

    /// <summary>
    /// The transition time with the fighter's flat speed modifier: each point subtracts <see cref="SecondsPerSpeedPoint"/>,
    /// down to the transition's own least time (<see cref="AttackDefinition.MinTime"/>); a negative modifier adds time.
    /// </summary>
    public static float EdgeTime(AttackDefinition from, AttackDefinition to, int speedModifier)
    {
        float t = EdgeTime(from, to);
        if (speedModifier == 0) return t;
        return MathF.Max(MathF.Min(t, to.MinTime), t - speedModifier * SecondsPerSpeedPoint);
    }

    /// <summary>The pool a pose can go to: each target node and the transition time to it.</summary>
    public IEnumerable<(AttackDefinition To, float Time)> PosePool(string name)
    {
        var from = PoseNode(name);
        if (from == null) yield break;
        foreach (var n in from.Next)
            if (PoseNode(n) is { } to) yield return (to, EdgeTime(from, to));
    }

    /// <summary>The strike a windup carries on into by itself: the first Strike in its pool.</summary>
    public AttackDefinition? AutoStrike(AttackDefinition windup)
    {
        foreach (var name in windup.Next)
            if (PoseNode(name) is { Stage: PoseStage.Strike } s) return s;
        return null;
    }

    public bool HasMoves => Moves is { Count: > 0 } || IsPoseGraph;

    public AttackDefinition? Move(string name)
    {
        foreach (var m in Moves) if (m.Name == name) return m;
        return null;
    }

    public int MoveIndex(string name)
    {
        for (int i = 0; i < Moves.Count; i++) if (Moves[i].Name == name) return i;
        return -1;
    }
}

/// <summary>
/// A bind rail (<c>{ bone, offset, vector, slide }</c>): a segment from the socket (bone + offset, in the bone's frame)
/// along <see cref="Vector"/>. A blow that binds is held against it: at the point it met (no slide), or sliding along it to
/// the end over the bind (slide).
/// </summary>
/// <summary>Which button picks a move.</summary>
public enum MoveInput : byte
{
    Light = 0,
    Heavy,
}

/// <summary>The direction held when a move is picked (relative to the character: forward is the way it faces).</summary>
public enum MoveDirection : byte
{
    Any = 0,
    Neutral,
    Forward,
    Back,
    Left,
    Right,
    /// <summary>Left or right.</summary>
    Side,
}

public enum AttackHeight : byte
{
    Mid = 0,
    High,
    Low
}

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

/// <summary>What a pose graph node is.</summary>
public enum PoseStage : byte
{
    /// <summary>A blow: the move into it is the hit window.</summary>
    Strike = 0,
    /// <summary>The stance it fights from and comes back to.</summary>
    Guard,
    /// <summary>A loading pose: it carries on into the first strike in its pool by itself.</summary>
    Windup,
    /// <summary>A pose the body recovers into after a blow (held, then back to the guard unless something is pressed).</summary>
    Recovery,
    /// <summary>
    /// A block: the pose a limb takes to meet a blow coming in at its <see cref="AttackDefinition.Height"/> (High, Mid or
    /// Low) with its <see cref="AttackDefinition.Limb"/>. Never pressed into: the defence picks the best one for where the
    /// blow is going (CombatActionSystem.Blocks), and a blow that binds on it is pushed off the way its
    /// <see cref="AttackDefinition.Deflect"/> says.
    /// </summary>
    Block,
}

/// <summary>Which way a block turns a parried blow's weapon off its line.</summary>
public enum ParryDeflect : byte
{
    /// <summary>Out to the side of the blocking limb.</summary>
    Aside = 0,
    /// <summary>Lifted up and over.</summary>
    Up,
    /// <summary>Pressed down.</summary>
    Down,
    /// <summary>Wound round: to the block's side and a little back toward the attacker.</summary>
    Around,
}

/// <summary>What a weapon's zone does on contact.</summary>
public enum ZoneKind : byte
{
    /// <summary>A sharp edge: it cuts.</summary>
    Edge = 0,
    /// <summary>A point: it pierces.</summary>
    Point,
    /// <summary>The flat, the haft or the guard: it bludgeons.</summary>
    Flat,
    /// <summary>A fist, elbow, knee, foot or a hammer's head: it bludgeons.</summary>
    Bludgeon,
}

/// <summary>What a zone is made of (what a clash does to it, see <see cref="Asswipe.Shared.Combat.ClashMath"/>).</summary>
public enum ZoneMaterial : byte
{
    Steel = 0,
    Wood,
    Flesh,
    Chitin,
    Plate,
}

/// <summary>A zone of a weapon: where on it contact happens (in the weapon's frame, along its length) and what it does.</summary>
public sealed class WeaponZone
{
    public string Name = string.Empty;
    public ZoneKind Kind = ZoneKind.Edge;
    public ZoneMaterial Material = ZoneMaterial.Steel;
    /// <summary>The zone's ends along the weapon (m from the hand); a point has only <see cref="From"/>.</summary>
    public System.Numerics.Vector3 From, To;
}

public enum MoveTier : byte
{
    /// <summary>A starter when it is a <see cref="AttackDefinition.Start"/> move, else a chain attack.</summary>
    Auto = 0,
    Starter,
    Variation,
    Chain
}

public enum MoveKind : byte
{
    Strike = 0,
    /// <summary>Takes hold of the opponent at <see cref="AttackDefinition.Socket"/>.</summary>
    Grip,
    /// <summary>Breaks every grip and pushes both apart, back to striking range.</summary>
    Shove,
    /// <summary>Pulls or trips across the opponent's stance (needs a grip; a sweep at the legs does not).</summary>
    Trip
}

/// <summary>Which body half a pose step drives.</summary>
public enum AttackBody : byte
{
    Full = 0,
    Upper,
    Lower,
}

/// <summary>How a pose step's blend accelerates.</summary>
public enum StepEase : byte
{
    Smooth = 0,
    Linear,
    /// <summary>Starts slow, ends fast (a strike that whips through).</summary>
    In,
    /// <summary>Starts fast, ends slow (settling into a guard).</summary>
    Out,
    /// <summary>Snaps to the pose at the step's start.</summary>
    Step,
}

/// <summary>
/// One link of an attack's pose chain: a <see cref="PoseChainStep"/> (pose, its own travel duration, hold, ease, weight)
/// plus the attack-only fields.
/// </summary>
public sealed class AttackPoseStep : PoseChainStep
{
    /// <summary>Optional leg pose for this step. When set, <see cref="PoseChainStep.Pose"/> drives the upper body and this drives the legs.</summary>
    public ProtoId<PosePrototype> Legs = default;
    public AttackBody Body = AttackBody.Full;
    /// <summary>This step is part of the active window: the limb sweep checks for hits while it plays.</summary>
    public bool Strike = false;
}

/// <summary>Timing and sampling of <see cref="AttackDefinition.Steps"/> pose chains.</summary>
public static class AttackChain
{
    /// <summary>Windup, active and recovery seconds of an attack: from its chain when it has one, else its own fields.</summary>
    public static (float Windup, float Active, float Recovery) Timing(AttackDefinition atk)
    {
        if (!atk.HasChain) return (atk.Windup, atk.Active, atk.Recovery);
        StrikeRange(atk, out int first, out int last);
        float scale = 1f / MathF.Max(0.05f, atk.TimeScale);
        float windup = 0f, active = 0f, recovery = MathF.Max(0f, atk.Return);
        for (int i = 0; i < atk.Steps.Count; i++)
        {
            float len = atk.Steps[i].Length;
            if (i < first) windup += len;
            else if (i <= last) active += len;
            else recovery += len;
        }
        return (MathF.Max(1e-3f, windup * scale), MathF.Max(1e-3f, active * scale), MathF.Max(1e-3f, recovery * scale));
    }

    /// <summary>First and last strike steps (the last step when none is marked).</summary>
    public static void StrikeRange(AttackDefinition atk, out int first, out int last)
    {
        first = last = -1;
        for (int i = 0; i < atk.Steps.Count; i++)
        {
            if (!atk.Steps[i].Strike) continue;
            if (first < 0) first = i;
            last = i;
        }
        if (first < 0) first = last = atk.Steps.Count - 1;
    }

    /// <summary>Seconds into the chain (unscaled, as authored) for an attack in <paramref name="state"/> at <paramref name="stateTime"/>.</summary>
    public static float ChainTime(AttackDefinition atk, CombatActionState state, float stateTime)
    {
        var (w, a, _) = Timing(atk);
        float t = state switch
        {
            CombatActionState.Windup => stateTime,
            CombatActionState.Active => w + stateTime,
            CombatActionState.Recovery => w + a + stateTime,
            _ => 0f,
        };
        return t * MathF.Max(0.05f, atk.TimeScale);
    }

    /// <summary>
    /// Where the chain is at <paramref name="time"/> (authored seconds): blending from step <paramref name="from"/> (-1 =
    /// locomotion) into step <paramref name="to"/> (-1 = back to locomotion, after the last step) at eased weight
    /// <paramref name="weight"/>.
    /// </summary>
    public static void Sample(AttackDefinition atk, float time, out int from, out int to, out float weight) =>
        PoseChainMath.Sample(atk.Steps, time, atk.Return, loop: false, reverse: false, out from, out to, out weight);

    public static float Ease(StepEase ease, float t) => PoseChainMath.Ease(ease, t);
}

/// <summary>The limb an attack strikes with.</summary>
public enum AttackLimb : byte
{
    HandR = 0,
    HandL,
    FootR,
    FootL,
    /// <summary>Clinch strikes: the knee (the thigh's end) and the elbow (the upper arm's end).</summary>
    KneeR,
    KneeL,
    ElbowR,
    ElbowL,
}

/// <summary>
/// One body half of an attack's animation: a windup pose blended in over the windup, a strike pose snapped to over the
/// active window (overshooting by <see cref="Overshoot"/> for follow-through), and both eased out over the recovery.
/// Poses are <see cref="PosePrototype"/> assets (Assets/Prototypes/Poses), so they can be re-authored in the Animation Editor.
/// </summary>
public sealed class AttackPoseOverride
{
    public ProtoId<PosePrototype> Windup = default;
    public ProtoId<PosePrototype> Strike = default;
    /// <summary>Follow-through past the strike pose at the end of the active window (0 = none, 0.2 = 20%).</summary>
    public float Overshoot = 0.15f;
    /// <summary>Overall weight of this half's override (lets a light jab only partly override the walk's arms).</summary>
    public float Weight = 1f;
}
