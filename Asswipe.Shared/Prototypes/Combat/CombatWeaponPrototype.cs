using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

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
    /// <summary>The kind of damage it does when it gets through (a spear: Piercing); unset: by <see cref="DamageType"/>.</summary>
    public ProtoId<DamagePrototype> Wound;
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

    public CombatWeaponPrototype WithGraph(CombatGraphPrototype graph, List<AttackDefinition> moves)
    {
        var copy = (CombatWeaponPrototype)MemberwiseClone();
        copy.Graph = graph.ID;
        copy.MovesetPenalty = graph.MovesetPenalty;
        copy.PoseGraph = moves;
        copy.InvalidateGraph();
        return copy;
    }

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


