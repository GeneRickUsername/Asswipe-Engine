using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.UI;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>The Pose Graph's drawing: arrowed edges on the floor, rings under the nodes, and the name and time labels.</summary>
public sealed partial class PoseGraphEditorSystem
{
    private const float FloorLift = 0.02f;

    /// <summary>Edge indices drawn (and labelled) last frame (tests, debug).</summary>
    public readonly List<int> DrawnEdges = new();
    public readonly List<int> LabelledEdges = new();

    private readonly HashSet<int> _pathEdges = new();

    private bool Related(PoseGraphEdge e) =>
        e.From == _from || e.To == _from || (_to >= 0 && (e.From == _to || e.To == _to));

    private Vector4 EdgeColor(PoseGraphEdge e)
    {
        bool clinch = _graph.Nodes[e.From].InClinch || _graph.Nodes[e.To].InClinch;
        if (e.Kind == PoseGraphEdgeKind.Return) return ReturnColor;
        if (e.Kind == PoseGraphEdgeKind.Carry) return CarryColor;
        if (clinch) return ClinchColor;
        return e.Kind == PoseGraphEdgeKind.Link ? LinkColor : StartColor;
    }

    private bool EdgeVisible(PoseGraphEdge e) =>
        e.Kind != PoseGraphEdgeKind.Return || _showReturns || _pathEdges.Contains(e.Index) || Related(e);

    private bool EdgeLabelled(PoseGraphEdge e) => _labelMode switch
    {
        LabelMode.All => EdgeVisible(e),
        LabelMode.None => _pathEdges.Contains(e.Index),
        // Selection: everything into and out of the picked nodes, the path, and the stance's own starts.
        _ => _pathEdges.Contains(e.Index) || Related(e) || (e.From == _graph.Stance && e.Kind != PoseGraphEdgeKind.Return),
    };

    /// <summary>The edge's two floor points (shortened clear of the nodes, offset sideways when the reverse edge exists) and its mid point.</summary>
    private bool EdgeSpan(PoseGraphEdge e, out Vector2 a, out Vector2 b)
    {
        Vector2 pa = _graph.Nodes[e.From].Position, pb = _graph.Nodes[e.To].Position;
        Vector2 d = pb - pa;
        float len = d.Length();
        a = pa; b = pb;
        if (len < 1e-3f) return false;
        d /= len;
        Vector2 side = new(-d.Y, d.X);
        // Both directions present: each runs on its own side of the line between the two nodes.
        float off = _graph.Edge(e.To, e.From) != null ? 0.17f : 0f;
        a = pa + d * NodeRadius + side * off;
        b = pb - d * NodeRadius + side * off;
        return true;
    }

    private void DrawGraph()
    {
        DrawnEdges.Clear();
        LabelledEdges.Clear();
        if (!_overlay.IsAlive()) return;
        _view.BeginDots(_overlay);
        var pen = _view.Pen;

        _pathEdges.Clear();
        foreach (int i in _path) _pathEdges.Add(i);
        int playingEdge = CurrentSegment >= 0 && CurrentSegment < _timeline.Count ? _timeline[CurrentSegment].Edge : -1;

        // Nodes: a ring on the floor (the picked start and end in their colours), and the stage spot.
        foreach (var node in _graph.Nodes)
        {
            var c = World(node.Position, FloorLift);
            bool from = node.Index == _from, to = node.Index == _to;
            pen.Circle(c, Vector3.UnitX, Vector3.UnitZ, NodeRadius * 0.85f, from ? FromColor : to ? ToColor : NodeRingColor, 28, from || to ? 3f : 1.5f);
            if (from && to) pen.Circle(c, Vector3.UnitX, Vector3.UnitZ, NodeRadius * 0.7f, ToColor, 28, 3f);
        }
        var stage = World(StageSpot, FloorLift);
        pen.Circle(stage, Vector3.UnitX, Vector3.UnitZ, 0.75f, StageColor, 36, 2.5f);

        // Edges: the path drawn last (on top) and thicker.
        foreach (var pass in new[] { false, true })
        {
            foreach (var e in _graph.Edges)
            {
                bool onPath = _pathEdges.Contains(e.Index);
                if (onPath != pass || !EdgeVisible(e)) continue;
                Vector4 color = onPath ? PathColor : EdgeColor(e);
                bool dim = !onPath && _from >= 0 && !Related(e) && e.Kind != PoseGraphEdgeKind.Return;
                // Edges that don't touch the picked nodes step back so the picked ones read.
                if (dim) color.W *= e.Kind == PoseGraphEdgeKind.Link ? 0.22f : 0.45f;
                float thick = onPath ? (e.Index == playingEdge ? 4.5f : 3.5f) : e.Kind == PoseGraphEdgeKind.Return ? 1.25f : 2f;

                if (e.From == e.To)
                {
                    // A move that links on to itself: a loop beside the node.
                    var center = World(_graph.Nodes[e.From].Position + new Vector2(NodeRadius + 0.35f, -0.35f), FloorLift);
                    pen.Circle(center, Vector3.UnitX, Vector3.UnitZ, 0.32f, color, 20, thick, 0.6f, MathF.Tau - 1.2f);
                    var tip = center + new Vector3D<double>(MathF.Cos(0.6f) * 0.32f, 0, MathF.Sin(0.6f) * 0.32f);
                    pen.Arrow(tip + new Vector3D<double>(0.12, 0, -0.12), tip, color, thick, 0.2f);
                }
                else
                {
                    if (!EdgeSpan(e, out Vector2 a, out Vector2 b)) continue;
                    if (e.Kind == PoseGraphEdgeKind.Return && _graph.PoseMode) DashedArrow(a, b, color, thick);
                    else pen.Arrow(World(a, FloorLift), World(b, FloorLift), color, thick, 0.32f);
                }
                DrawnEdges.Add(e.Index);
            }
        }

        // The marker running along the edge being played.
        if (playingEdge >= 0 && _playing && EdgeProgress(playingEdge, out float p))
        {
            var e = _graph.Edges[playingEdge];
            if (e.From != e.To && EdgeSpan(e, out Vector2 a, out Vector2 b))
                pen.Point(World(Vector2.Lerp(a, b, p), FloorLift), PathColor, 11f);
        }
        _view.EndDots();
    }

    /// <summary>The implicit "nothing pressed" edge of the pose graph: dashes along the floor, with the arrow head at the end.</summary>
    private void DashedArrow(Vector2 a, Vector2 b, Vector4 color, float thick)
    {
        var pen = _view.Pen;
        float len = Vector2.Distance(a, b);
        const float dash = 0.22f, gap = 0.16f;
        int n = Math.Max(1, (int)(len / (dash + gap)));
        for (int i = 0; i < n; i++)
        {
            float t0 = i * (dash + gap) / len, t1 = MathF.Min(1f, (i * (dash + gap) + dash) / len);
            if (i == n - 1) t1 = 1f;
            var p0 = World(Vector2.Lerp(a, b, t0), FloorLift);
            var p1 = World(Vector2.Lerp(a, b, t1), FloorLift);
            if (i == n - 1) pen.Arrow(p0, p1, color, thick, 0.32f);
            else pen.Line(p0, p1, color, thick);
        }
    }

    /// <summary>How far (0..1) the playing time is through the segments that make up an edge.</summary>
    private bool EdgeProgress(int edge, out float p)
    {
        p = 0f;
        float start = float.MaxValue, end = float.MinValue;
        foreach (var s in _timeline)
        {
            if (s.Edge != edge) continue;
            start = MathF.Min(start, s.Start);
            end = MathF.Max(end, s.Start + s.Length);
        }
        if (end <= start) return false;
        p = Math.Clamp((_playTime - start) / (end - start), 0f, 1f);
        return true;
    }

    // =====================================================================================================
    // Labels
    // =====================================================================================================

    private void SyncLabels()
    {
        if (!_labels.IsAlive()) return;

        // Names over the characters (clickable), plus the stage's.
        int needed = _graph.Nodes.Count + 1;
        while (_nodeLabels.Count < needed)
        {
            Entity l = Proto.SpawnWidget("PoseGraphNodeLabel", parent: _labels);
            if (l == Entity.Null) break;
            _nodeLabels.Add(l);
        }
        for (int i = 0; i < _nodeLabels.Count; i++)
        {
            Entity l = _nodeLabels[i];
            if (!l.IsAlive()) continue;
            bool isStage = i == _graph.Nodes.Count;
            bool used = i <= _graph.Nodes.Count;
            Vector2 spot = isStage ? StageSpot : used ? _graph.Nodes[i].Position : default;
            Vector2 at = spot + new Vector2(0f, LabelAhead);
            Vector2 screen = default;
            bool visible = used && EditorViewport.TryProject(World(at, FloorLift), out screen);
            l.Get<WidgetComponent>().Visible = visible;
            if (!visible) continue;
            l.Get<WidgetRectComponent>().Position = screen;
            ref var row = ref l.Get<ListRowComponent>();
            row.Index = isStage ? -1 : i;
            Vector4 bg = LabelNormal;
            string text;
            if (isStage)
            {
                text = "SEQUENCE\n" + (_playing ? $"{_playTime:0.00} s" : "stopped");
                bg = LabelPath;
            }
            else
            {
                var node = _graph.Nodes[i];
                text = _graph.PoseMode && node.Move != null
                    ? (node.Move.Stage == Asswipe.Shared.Prototypes.Combat.PoseStage.Guard ? $"{node.Name.ToUpperInvariant()}\nguard" : $"{node.Name}\n{node.Move.Stage} {node.Move.Time:0.00}s")
                    : node.Move != null
                    ? $"{node.Name}\n{Timing(node)}"
                    : node.Kind == PoseGraphNodeKind.Clinch ? "CLINCH\nlocked up" : "STANCE\nguard";
                if (i == _from) bg = LabelFrom;
                else if (i == _to) bg = LabelTo;
                else if (_path.Any(e => _graph.Edges[e].To == i)) bg = LabelPath;
            }
            if (l.Has<WidgetStateColorsComponent>()) l.Get<WidgetStateColorsComponent>().Normal = bg;
            SetText(l, text);
        }

        // Edge times.
        int k = 0;
        foreach (var e in _graph.Edges)
        {
            if (!EdgeLabelled(e)) continue;
            Vector2 mid;
            if (e.From == e.To) mid = _graph.Nodes[e.From].Position + new Vector2(NodeRadius + 0.75f, -0.75f);
            else if (EdgeSpan(e, out Vector2 a, out Vector2 b))
            {
                // Two-thirds along, so the two directions of a pair don't share a spot.
                mid = Vector2.Lerp(a, b, 0.62f);
            }
            else continue;
            if (!EditorViewport.TryProject(World(mid, FloorLift), out Vector2 screen)) continue;
            while (_edgeLabels.Count <= k)
            {
                Entity l = Proto.SpawnWidget("PoseGraphEdgeLabel", parent: _labels);
                if (l == Entity.Null) return;
                _edgeLabels.Add(l);
            }
            Entity label = _edgeLabels[k++];
            if (!label.IsAlive()) continue;
            label.Get<WidgetComponent>().Visible = true;
            label.Get<WidgetRectComponent>().Position = screen;
            SetText(label, $"{e.Time:0.00}s");
            if (label.Has<WidgetTextComponent>())
            {
                var c = _pathEdges.Contains(e.Index) ? PathColor : EdgeColor(e);
                label.Get<WidgetTextComponent>().Color = new Vector4(c.X, c.Y, c.Z, 1f);
            }
            LabelledEdges.Add(e.Index);
        }
        for (; k < _edgeLabels.Count; k++)
            if (_edgeLabels[k].IsAlive()) _edgeLabels[k].Get<WidgetComponent>().Visible = false;
    }

    private static string Timing(PoseGraphNode node)
    {
        var (w, a, r) = Asswipe.Shared.Prototypes.Combat.AttackChain.Timing(node.Move!);
        return $"{w:0.00}/{a:0.00}/{r:0.00}";
    }
}
