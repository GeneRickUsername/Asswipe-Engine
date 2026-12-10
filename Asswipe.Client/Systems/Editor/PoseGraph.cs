using System.Numerics;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Editor;

public enum PoseGraphNodeKind : byte
{
    /// <summary>The guard stance: no move running.</summary>
    Stance = 0,
    /// <summary>Locked up in the clinch, no move running.</summary>
    Clinch,
    /// <summary>A move (its node shows its strike pose).</summary>
    Move,
}

public enum PoseGraphEdgeKind : byte
{
    /// <summary>Stance (or clinch) into a move: its windup and strike.</summary>
    Start = 0,
    /// <summary>A move's "next" link: the first part of its recovery, then the next move's windup and strike.</summary>
    Link,
    /// <summary>A move back to the stance (or the clinch): its whole recovery.</summary>
    Return,
    /// <summary>Stance into the clinch (the engage time).</summary>
    Engage,
    /// <summary>Pose graph: a windup carrying on by itself into the strike it loads.</summary>
    Carry,
}

public sealed class PoseGraphNode
{
    public int Index;
    public string Name = string.Empty;
    public PoseGraphNodeKind Kind;
    public AttackDefinition? Move;
    /// <summary>Column (tier) and row of the layout, and the node's spot on the plane (metres, x right, z toward the camera).</summary>
    public int Column, Row;
    public Vector2 Position;
    public bool InClinch;
    /// <summary>Where the node's move goes when no press links it on (the stance, or the clinch for clinch moves).</summary>
    public int ReturnTo;
}

public sealed class PoseGraphEdge
{
    public int Index;
    public int From, To;
    public PoseGraphEdgeKind Kind;
    /// <summary>Seconds from the "from" node's pose to the "to" node's pose (authored, agility 1001).</summary>
    public float Time;
    /// <summary>How <see cref="Time"/> is made up, for the info panel.</summary>
    public string Breakdown = string.Empty;
}

/// <summary>
/// The combat move graph of one weapon, read straight from its <see cref="CombatWeaponPrototype"/> (Weapons.yml), as the Pose
/// Graph editor shows it: the guard stance, every move (each shown in its strike pose), and for weapons with clinch moves the
/// clinch and its own list. Edges carry the time it takes to go from one node's pose to the next node's pose, worked out the
/// way <see cref="Combat.CombatActionSystem"/> plays them:
/// <list type="bullet">
/// <item>stance to a move: windup + active (the strike lands at the end of the active window);</item>
/// <item>a move to one of its "next" links: <see cref="Combat.CombatActionSystem.LinkPoint"/> of its recovery (when a queued press
/// starts the next move), then the next move's windup + active;</item>
/// <item>a move back to the stance: its whole recovery; the stance to the clinch: the clinch's engage time.</item>
/// </list>
/// Weapons without a move map (a combo list and a heavy) are shown as the combo chain: stance to the first combo step, each
/// step to the next, and stance to the heavy. <see cref="BuildTimeline"/> turns a path into the phases the editor plays.
/// </summary>
public sealed class PoseGraph
{
    public readonly List<PoseGraphNode> Nodes = new();
    public readonly List<PoseGraphEdge> Edges = new();
    public CombatWeaponPrototype? Weapon;
    public int Stance = -1, Clinch = -1;
    /// <summary>Built from the weapon's pose graph (one node per pose) rather than its move map or combo.</summary>
    public bool PoseMode;

    public const float ColumnSpacing = 5f;
    public const float RowSpacing = 3.2f;
    /// <summary>Gap (m) between the striking section and the clinch section of the plane.</summary>
    public const float ClinchGap = 2.6f;

    public static float LinkPoint => Combat.CombatActionSystem.LinkPoint;

    public PoseGraphNode? Node(string name) => Nodes.FirstOrDefault(n => n.Name == name);

    public IEnumerable<PoseGraphEdge> OutEdges(int node) => Edges.Where(e => e.From == node);

    public PoseGraphEdge? Edge(int from, int to) => Edges.FirstOrDefault(e => e.From == from && e.To == to);

    // =========================================================================================================
    // Building
    // =========================================================================================================

    public static PoseGraph Build(CombatWeaponPrototype weapon, float engageTime = 0.3f)
    {
        var g = new PoseGraph { Weapon = weapon };
        if (weapon.IsPoseGraph)
        {
            g.BuildPoses(weapon);
            return g;
        }
        g.Stance = g.AddNode("Stance", PoseGraphNodeKind.Stance, null, 0);
        if (weapon.HasMoves) g.BuildMoveMap(weapon, engageTime);
        else g.BuildCombo(weapon);
        g.Layout();
        return g;
    }

    private int AddNode(string name, PoseGraphNodeKind kind, AttackDefinition? move, int column, bool clinch = false)
    {
        var n = new PoseGraphNode { Index = Nodes.Count, Name = name, Kind = kind, Move = move, Column = column, InClinch = clinch };
        Nodes.Add(n);
        return n.Index;
    }

    private void AddEdge(int from, int to, PoseGraphEdgeKind kind)
    {
        if (from < 0 || to < 0 || Edge(from, to) != null) return;
        var e = new PoseGraphEdge { Index = Edges.Count, From = from, To = to, Kind = kind };
        var a = Nodes[from].Move;
        var b = Nodes[to].Move;
        switch (kind)
        {
            case PoseGraphEdgeKind.Start:
            {
                var (w, act, _) = AttackChain.Timing(b!);
                e.Time = w + act;
                e.Breakdown = $"windup {w:0.00} + strike {act:0.00}";
                break;
            }
            case PoseGraphEdgeKind.Link:
            {
                var (_, _, r) = AttackChain.Timing(a!);
                var (w, act, _) = AttackChain.Timing(b!);
                e.Time = r * LinkPoint + w + act;
                e.Breakdown = $"{LinkPoint * 100:0}% recovery {r * LinkPoint:0.00} + windup {w:0.00} + strike {act:0.00}";
                break;
            }
            case PoseGraphEdgeKind.Return:
            {
                var (_, _, r) = AttackChain.Timing(a!);
                e.Time = r;
                e.Breakdown = $"recovery {r:0.00}";
                break;
            }
            case PoseGraphEdgeKind.Engage:
                e.Breakdown = "lock-up (engage time)";
                break;
        }
        Edges.Add(e);
    }

    private static int TierColumn(AttackDefinition m) => m.Tier switch
    {
        MoveTier.Starter => 1,
        MoveTier.Variation => 2,
        MoveTier.Chain => 3,
        _ => m.Start ? 1 : 3,
    };

    private void BuildMoveMap(CombatWeaponPrototype w, float engageTime)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        bool anyClinch = w.Moves.Any(m => m.Clinch);
        if (anyClinch) Clinch = AddNode("Clinch", PoseGraphNodeKind.Clinch, null, 0, clinch: true);

        foreach (var m in w.Moves)
        {
            if (index.ContainsKey(m.Name)) continue;
            index[m.Name] = AddNode(m.Name, PoseGraphNodeKind.Move, m, m.Clinch ? 1 : TierColumn(m), m.Clinch);
        }

        if (Clinch >= 0)
        {
            AddEdge(Stance, Clinch, PoseGraphEdgeKind.Engage);
            Edges[^1].Time = MathF.Max(0f, engageTime);
            Edges[^1].Breakdown = $"lock-up {engageTime:0.00} inside engage distance";
        }

        foreach (var m in w.Moves)
        {
            int me = index[m.Name];
            var node = Nodes[me];
            // A shove breaks the clinch: it comes back out to the stance. Every other clinch move stays in the clinch.
            node.ReturnTo = m.Clinch && m.Kind != MoveKind.Shove ? Clinch : Stance;
            if (m.Clinch) AddEdge(Clinch, me, PoseGraphEdgeKind.Start); // clinched, every clinch move is a start
            else if (m.Start) AddEdge(Stance, me, PoseGraphEdgeKind.Start);
            foreach (var next in m.Next)
                if (index.TryGetValue(next, out int to)) AddEdge(me, to, PoseGraphEdgeKind.Link);
            AddEdge(me, node.ReturnTo, PoseGraphEdgeKind.Return);
        }
    }

    /// <summary>
    /// The weapon's pose graph (<see cref="CombatWeaponPrototype.PoseGraph"/>): one node per pose. Edges are each pose's pool
    /// (<see cref="AttackDefinition.Next"/>) timed by <see cref="CombatWeaponPrototype.EdgeTime"/>: out of the guard they are
    /// starts, out of a windup the carry into its strike, otherwise links. A strike or recovery pose also has the implicit
    /// way back to its <see cref="AttackDefinition.ReturnTo"/> when nothing is pressed (drawn dashed). Columns are how many
    /// steps a pose is from the guard.
    /// </summary>
    private void BuildPoses(CombatWeaponPrototype w)
    {
        PoseMode = true;
        w.ResolveGraph();
        var guard = w.GuardNode;
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var p in w.PoseGraph)
        {
            if (index.ContainsKey(p.Name)) continue;
            bool isGuard = ReferenceEquals(p, guard);
            index[p.Name] = AddNode(p.Name, isGuard ? PoseGraphNodeKind.Stance : PoseGraphNodeKind.Move, p, 0);
            if (isGuard) Stance = index[p.Name];
        }
        if (Stance < 0) return;

        foreach (var p in w.PoseGraph)
        {
            int me = index[p.Name];
            var node = Nodes[me];
            var back = w.PoseNode(p.ReturnTo) ?? guard;
            node.ReturnTo = back != null && index.TryGetValue(back.Name, out int r) ? r : Stance;
            foreach (var name in p.Next)
            {
                if (!index.TryGetValue(name, out int to)) continue;
                var target = Nodes[to].Move!;
                var kind = me == Stance ? PoseGraphEdgeKind.Start
                    : p.Stage == PoseStage.Windup ? PoseGraphEdgeKind.Carry
                    : PoseGraphEdgeKind.Link;
                AddPoseEdge(me, to, kind, CombatWeaponPrototype.EdgeTime(p, target), p.Times != null && p.Times.ContainsKey(name));
            }
            if (p.Stage is PoseStage.Strike or PoseStage.Recovery && node.ReturnTo != me && back != null)
                AddPoseEdge(me, node.ReturnTo, PoseGraphEdgeKind.Return, CombatWeaponPrototype.EdgeTime(p, back), p.Times != null && p.Times.ContainsKey(back.Name));
        }

        // Columns: steps from the guard (breadth first); anything the guard can't reach goes last.
        var depth = Enumerable.Repeat(-1, Nodes.Count).ToArray();
        var queue = new Queue<int>();
        depth[Stance] = 0;
        queue.Enqueue(Stance);
        while (queue.Count > 0)
        {
            int u = queue.Dequeue();
            foreach (var e in Edges)
            {
                if (e.From != u || e.Kind == PoseGraphEdgeKind.Return || depth[e.To] >= 0) continue;
                depth[e.To] = depth[u] + 1;
                queue.Enqueue(e.To);
            }
        }
        int deepest = depth.Max();
        for (int i = 0; i < Nodes.Count; i++) Nodes[i].Column = depth[i] >= 0 ? depth[i] : deepest + 1;
        foreach (var column in Nodes.GroupBy(n => n.Column))
        {
            var list = column.ToList();
            for (int i = 0; i < list.Count; i++)
            {
                list[i].Row = i;
                list[i].Position = new Vector2(list[i].Column * ColumnSpacing, (i - (list.Count - 1) * 0.5f) * RowSpacing);
            }
        }
    }

    private void AddPoseEdge(int from, int to, PoseGraphEdgeKind kind, float time, bool own)
    {
        if (Edge(from, to) != null) return;
        var target = Nodes[to].Move!;
        string into = kind == PoseGraphEdgeKind.Return ? $"back to {target.Name} when nothing is pressed" : $"into {target.Name} ({target.Stage})";
        Edges.Add(new PoseGraphEdge
        {
            Index = Edges.Count, From = from, To = to, Kind = kind, Time = time,
            Breakdown = $"{into}: {time:0.00} s{(own ? " (this pose's own time for it)" : "")}",
        });
    }

    private void BuildCombo(CombatWeaponPrototype w)
    {
        int prev = -1;
        for (int i = 0; i < w.Combo.Count; i++)
        {
            var m = w.Combo[i];
            int me = AddNode(m.Name, PoseGraphNodeKind.Move, m, Math.Min(3, i + 1));
            Nodes[me].ReturnTo = Stance;
            AddEdge(prev < 0 ? Stance : prev, me, prev < 0 ? PoseGraphEdgeKind.Start : PoseGraphEdgeKind.Link);
            AddEdge(me, Stance, PoseGraphEdgeKind.Return);
            prev = me;
        }
        if (w.Heavy != null)
        {
            int heavy = AddNode(w.Heavy.Name, PoseGraphNodeKind.Move, w.Heavy, 1);
            Nodes[heavy].ReturnTo = Stance;
            AddEdge(Stance, heavy, PoseGraphEdgeKind.Start);
            AddEdge(heavy, Stance, PoseGraphEdgeKind.Return);
        }
    }

    /// <summary>
    /// Columns by tier (stance, starters, variations, chain attacks) on the striking half of the plane; the clinch and its
    /// moves (two rows) on the half nearer the camera. Rows are centred on the stance.
    /// </summary>
    private void Layout()
    {
        var strike = Nodes.Where(n => !n.InClinch).ToList();
        foreach (var column in strike.GroupBy(n => n.Column))
        {
            var list = column.ToList();
            for (int i = 0; i < list.Count; i++)
            {
                list[i].Row = i;
                list[i].Position = new Vector2(list[i].Column * ColumnSpacing, (i - (list.Count - 1) * 0.5f) * RowSpacing);
            }
        }
        if (Clinch < 0) return;

        float maxZ = strike.Count > 0 ? strike.Max(n => n.Position.Y) : 0f;
        float z0 = maxZ + ClinchGap + RowSpacing * 0.5f;
        Nodes[Clinch].Position = new Vector2(0f, z0 + RowSpacing * 0.5f);
        var moves = Nodes.Where(n => n.InClinch && n.Kind == PoseGraphNodeKind.Move).ToList();
        int perRow = Math.Max(1, (moves.Count + 1) / 2);
        for (int i = 0; i < moves.Count; i++)
        {
            int row = i / perRow, col = i % perRow;
            moves[i].Row = row;
            moves[i].Column = 1 + col;
            float span = 3f * ColumnSpacing;
            float x = ColumnSpacing * 0.85f + (perRow > 1 ? col * span / (perRow - 1) : 0f);
            moves[i].Position = new Vector2(x, z0 + row * RowSpacing * 1.15f);
        }
    }

    // =========================================================================================================
    // Paths
    // =========================================================================================================

    /// <summary>
    /// The quickest path (least total transition time) from <paramref name="from"/> to <paramref name="to"/>, as edge
    /// indices. From a node to itself: a move is played on its own (an empty path); the stance or clinch has no path.
    /// False when <paramref name="to"/> cannot be reached.
    /// </summary>
    public bool TryFindPath(int from, int to, out List<int> path)
    {
        path = new List<int>();
        if (from < 0 || to < 0 || from >= Nodes.Count || to >= Nodes.Count) return false;
        if (from == to) return Nodes[from].Kind == PoseGraphNodeKind.Move;

        var dist = Enumerable.Repeat(float.PositiveInfinity, Nodes.Count).ToArray();
        var via = Enumerable.Repeat(-1, Nodes.Count).ToArray();
        var done = new bool[Nodes.Count];
        dist[from] = 0f;
        for (int iter = 0; iter < Nodes.Count; iter++)
        {
            int u = -1;
            for (int i = 0; i < Nodes.Count; i++)
                if (!done[i] && float.IsFinite(dist[i]) && (u < 0 || dist[i] < dist[u])) u = i;
            if (u < 0 || u == to) break;
            done[u] = true;
            foreach (var e in Edges)
            {
                if (e.From != u) continue;
                float d = dist[u] + MathF.Max(1e-4f, e.Time);
                if (d < dist[e.To]) { dist[e.To] = d; via[e.To] = e.Index; }
            }
        }
        if (!float.IsFinite(dist[to])) return false;
        for (int n = to; n != from; n = Edges[via[n]].From) path.Add(via[n]);
        path.Reverse();
        return true;
    }

    /// <summary>Sum of the path's edge times.</summary>
    public float PathTime(IReadOnlyList<int> path) => path.Sum(i => Edges[i].Time);

    // =========================================================================================================
    // Timelines
    // =========================================================================================================

    public enum Phase : byte { Hold, Windup, Active, Recovery }

    /// <summary>One stretch of a played sequence: a move in one of its phases (or a hold in the stance or the clinch).</summary>
    public readonly record struct Segment(int Node, Phase Phase, float Start, float Length, int Edge, bool Linked, float Full, int From = -1);

    /// <summary>
    /// The phases a path plays as a sequence: from the start node (a move is played from the stance), along every edge,
    /// and on to the stance (or the clinch) at the end, so the sequence ends at rest. A link cuts the move's recovery at
    /// <see cref="LinkPoint"/>, as the game does. <paramref name="startNode"/> is the first node, needed for an empty path.
    /// </summary>
    public List<Segment> BuildTimeline(int startNode, IReadOnlyList<int> path, float lead = 0.35f)
    {
        if (PoseMode) return BuildPoseTimeline(startNode, path, lead);
        var segs = new List<Segment>();
        float t = 0f;
        void Add(int node, Phase phase, float length, int edge, bool linked = false, float full = -1f)
        {
            if (length <= 1e-5f) return;
            segs.Add(new Segment(node, phase, t, length, edge, linked, full > 0f ? full : length));
            t += length;
        }
        void Strike(int node, int edge, bool linked)
        {
            var (w, a, _) = AttackChain.Timing(Nodes[node].Move!);
            Add(node, Phase.Windup, w, edge, linked);
            Add(node, Phase.Active, a, edge, linked);
        }

        var first = Nodes[startNode];
        int rest = first.Kind == PoseGraphNodeKind.Move ? first.ReturnTo : startNode;
        Add(rest, Phase.Hold, lead, -1);
        if (first.Kind == PoseGraphNodeKind.Move) Strike(startNode, -1, false);

        int current = startNode;
        foreach (int ei in path)
        {
            var e = Edges[ei];
            var from = Nodes[e.From];
            switch (e.Kind)
            {
                case PoseGraphEdgeKind.Start:
                    Strike(e.To, ei, false);
                    break;
                case PoseGraphEdgeKind.Link:
                {
                    var (_, _, r) = AttackChain.Timing(from.Move!);
                    Add(e.From, Phase.Recovery, r * LinkPoint, ei, full: r);
                    Strike(e.To, ei, true);
                    break;
                }
                case PoseGraphEdgeKind.Return:
                {
                    var (_, _, r) = AttackChain.Timing(from.Move!);
                    Add(e.From, Phase.Recovery, r, ei);
                    break;
                }
                case PoseGraphEdgeKind.Engage:
                    Add(e.To, Phase.Hold, MathF.Max(0.05f, e.Time), ei);
                    break;
            }
            current = e.To;
        }

        var last = Nodes[current];
        if (last.Kind == PoseGraphNodeKind.Move)
        {
            var (_, _, r) = AttackChain.Timing(last.Move!);
            Add(current, Phase.Recovery, r, -1);
            current = last.ReturnTo;
        }
        Add(current, Phase.Hold, lead, -1);
        return segs;
    }

    /// <summary>
    /// Pose graph timeline: from the guard (through the quickest way to the start pose, when the guard's pool doesn't hold it)
    /// along the path, one move per edge, each taking the edge's time. A strike holds for its <see cref="AttackDefinition.Hold"/>
    /// before it moves on, a windup carries on into its strike, and the sequence ends by letting go: back to the strike's
    /// return pose (the guard) and a moment's rest. Segments: Windup or Active = moving into <see cref="Segment.Node"/> from
    /// <see cref="Segment.From"/>; Hold = holding a pose; Recovery = easing from a strike back to its return pose.
    /// </summary>
    private List<Segment> BuildPoseTimeline(int startNode, IReadOnlyList<int> path, float lead)
    {
        var segs = new List<Segment>();
        float t = 0f;
        void Add(int node, Phase phase, float length, int edge, int from = -1)
        {
            if (length <= 1e-5f) return;
            segs.Add(new Segment(node, phase, t, length, edge, false, length, from));
            t += length;
        }

        var edges = new List<int>();
        if (startNode != Stance && TryFindPath(Stance, startNode, out var leadIn)) edges.AddRange(leadIn.Select(i => -1 - i)); // lead-in: negative
        edges.AddRange(path);

        Add(Stance, Phase.Hold, lead, -1);
        int at = Stance;
        void MoveAlong(PoseGraphEdge e, int shownEdge)
        {
            var to = Nodes[e.To];
            if (e.Kind == PoseGraphEdgeKind.Return)
            {
                Add(e.From, Phase.Recovery, e.Time, shownEdge, e.To);
            }
            else
            {
                Add(e.To, to.Move!.Stage == PoseStage.Windup ? Phase.Windup : Phase.Active, e.Time, shownEdge, e.From);
                if (to.Move.Stage is PoseStage.Strike or PoseStage.Recovery) Add(e.To, Phase.Hold, to.Move.Hold, shownEdge);
            }
            at = e.To;
        }
        foreach (int code in edges)
        {
            bool leadEdge = code < 0;
            var e = Edges[leadEdge ? -1 - code : code];
            MoveAlong(e, leadEdge ? -1 : e.Index);
        }

        // Let go: a windup still carries into its strike, then back to the return pose.
        for (int guardLoop = 0; guardLoop < 4 && at != Stance; guardLoop++)
        {
            var node = Nodes[at];
            var next = node.Move!.Stage == PoseStage.Windup
                ? OutEdges(at).FirstOrDefault(e => e.Kind == PoseGraphEdgeKind.Carry)
                : OutEdges(at).FirstOrDefault(e => e.Kind == PoseGraphEdgeKind.Return);
            if (next == null) break;
            MoveAlong(next, -1);
        }
        Add(at, Phase.Hold, lead, -1);
        return segs;
    }

    /// <summary>The segment playing at <paramref name="time"/> (clamped to the timeline) and the seconds into it.</summary>
    public static int SegmentAt(IReadOnlyList<Segment> segs, float time, out float local)
    {
        local = 0f;
        if (segs.Count == 0) return -1;
        for (int i = 0; i < segs.Count; i++)
        {
            if (time < segs[i].Start + segs[i].Length || i == segs.Count - 1)
            {
                local = Math.Clamp(time - segs[i].Start, 0f, segs[i].Length);
                return i;
            }
        }
        return segs.Count - 1;
    }

    public static float Length(IReadOnlyList<Segment> segs) => segs.Count == 0 ? 0f : segs[^1].Start + segs[^1].Length;

    /// <summary>The action state a segment stands for (what AttackAnimationSystem reads to pose the attack).</summary>
    public static CombatActionComponent ActionOf(in Segment s, float local, int chain)
    {
        var a = new CombatActionComponent
        {
            State = s.Phase switch
            {
                Phase.Windup => CombatActionState.Windup,
                Phase.Active => CombatActionState.Active,
                Phase.Recovery => CombatActionState.Recovery,
                _ => CombatActionState.Idle,
            },
            StateTime = local,
            // A linked recovery is cut at the link point: its state length is still the whole recovery.
            StateLength = s.Full,
            ChainCount = chain,
        };
        return a;
    }
}
