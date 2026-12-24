using System.Numerics;
using System.Text;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Input;
using Silk.NET.Maths;
using Asswipe.Client.Graphics.Overlay;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Drives the "PoseGraphEditor" screen (Editor Selector > Combat Pose Graph): a visualizer of a weapon's combat move graph.
///
/// <para><b>Pose graphs.</b> A weapon with a <see cref="CombatWeaponPrototype.PoseGraph"/> (Fists) is drawn one node per
/// pose: the guard, its pool of windups and strikes, their smaller pools, with green edges out of the guard, blue pool links,
/// purple where a windup carries on into its strike, and the dashed "nothing pressed" way back to each strike's return
/// pose. Edge times are <see cref="CombatWeaponPrototype.EdgeTime"/>. Playback blends pose to pose as AttackAnimationSystem
/// does for pose graphs. The rest of this summary is about weapons that still use a move map or a combo.</para>
///
/// <para><b>The plane.</b> Every node of the <see cref="PoseGraph"/> (the guard stance, each move, the clinch) is a real
/// character standing on a floor plane in the node's pose: the stance and the clinch in the guard, each move in its strike
/// pose (windup and strike overrides at full weight, the way AttackAnimationSystem layers them). Columns are the move tiers
/// (stance, starters, variations, chain attacks); the clinch and its own list (knees, elbows, grips, shoves, trips) sit on
/// the half of the plane nearer the camera. Arrowed edges on the floor carry the seconds from one pose to the next: green
/// from the stance, blue for a move's "next" links, grey back to the stance, orange in and out of the clinch.</para>
///
/// <para><b>Sequences.</b> Click a character (or its name) to pick the start, Shift+click to pick the end. The quickest
/// path between them (least total time, <see cref="PoseGraph.TryFindPath"/>) is highlighted and played on the stage
/// character to the left of the graph, phase by phase as the game plays it (<see cref="PoseGraph.BuildTimeline"/>): each
/// move sampled from its authored timeline, and back to rest at the end. A marker runs along
/// the edge being played. With only a start picked, the stage plays that move on its own.</para>
///
/// <para>The graph is read from the prototypes every time it is built (Reload rebuilds it), so it follows Combat/Weapons/<id>.yml
/// whatever moves are added or taken out. Timings are as authored (agility 1001).</para>
///
/// Runs at Main / -60 like the other editors (before animation evaluation).
/// </summary>
public sealed partial class PoseGraphEditorSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private ClinchSystem _clinch = default!;

    public const string ScreenId = "PoseGraphEditor";
    public const string ActorPrototype = "PlayerEntity";
    public const string DefaultWeapon = "Fists";
    public const string GuardPose = Asswipe.Shared.Components.Animation.GuardPoseConfigComponent.DefaultPose;
    public static readonly Vector3D<double> PreviewOrigin = new(0.0, 5600.0, 0.0);

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    public enum LabelMode { Selection, All, None }

    private static readonly Vector4 StartColor = new(0.35f, 0.95f, 0.45f, 0.9f);
    private static readonly Vector4 LinkColor = new(0.35f, 0.7f, 1f, 0.9f);
    private static readonly Vector4 ReturnColor = new(0.7f, 0.7f, 0.75f, 0.35f);
    private static readonly Vector4 ClinchColor = new(1f, 0.6f, 0.2f, 0.9f);
    private static readonly Vector4 CarryColor = new(0.8f, 0.5f, 1f, 0.9f);
    private static readonly Vector4 PathColor = new(1f, 0.85f, 0.25f, 1f);
    private static readonly Vector4 FromColor = new(1f, 0.78f, 0.25f, 1f);
    private static readonly Vector4 ToColor = new(0.3f, 0.95f, 1f, 1f);
    private static readonly Vector4 NodeRingColor = new(0.75f, 0.75f, 0.8f, 0.35f);
    private static readonly Vector4 StageColor = new(1f, 0.85f, 0.25f, 0.6f);
    private static readonly Vector4 LabelNormal = new(0.06f, 0.06f, 0.07f, 0.86f);
    private static readonly Vector4 LabelFrom = new(0.36f, 0.27f, 0.06f, 0.95f);
    private static readonly Vector4 LabelTo = new(0.06f, 0.3f, 0.34f, 0.95f);
    private static readonly Vector4 LabelPath = new(0.2f, 0.18f, 0.08f, 0.92f);

    private static readonly float[] Speeds = { 0.1f, 0.25f, 0.5f, 1f, 2f };
    private const float NodeRadius = 0.55f;
    /// <summary>Name labels sit on the floor just in front of each character's feet.</summary>
    private const float LabelAhead = 0.75f;

    private EditorViewport _view = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null, _labels = Entity.Null;
    private Entity _status, _weaponLabel, _info, _fromLabel, _toLabel, _speedLabel, _pathLabel, _loopButton, _labelsButton, _returnsButton, _help;
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();

    private readonly List<string> _weapons = new();
    private int _weaponIndex;
    [Dependency] private StrikePoseSystem _strikePoses = default!;
    private EditorDropdowns _menus = default!;
    private EditorDropdown _styles = default!;
    private PoseGraph _graph = new();
    /// <summary>One character per node (same index), and the stage character that plays sequences.</summary>
    private readonly List<Entity> _actors = new();
    private readonly Dictionary<Entity, int> _actorNode = new();
    private Entity _stage = Entity.Null, _floor = Entity.Null;
    private readonly List<Entity> _nodeLabels = new();
    private readonly List<Entity> _edgeLabels = new();

    private int _from = -1, _to = -1;
    private List<int> _path = new();
    private bool _pathFound;
    private List<PoseGraph.Segment> _timeline = new();
    private float _playTime;
    private bool _playing, _loop = true;
    private int _speedIndex = 3;
    private LabelMode _labelMode = LabelMode.Selection;
    private bool _showReturns = true;
    private string _statusText = string.Empty;
    private bool _uiDirty = true;

    // --- Tests and tools ---
    public PoseGraph Graph => _graph;
    public IReadOnlyList<Entity> Actors => _actors;
    public Entity StageActor => _stage;
    public int From => _from;
    public int To => _to;
    public IReadOnlyList<int> Path => _path;
    public bool PathFound => _pathFound;
    public IReadOnlyList<PoseGraph.Segment> Timeline => _timeline;
    public float PlayTime => _playTime;
    public bool Playing => _playing;
    public string StatusText => _statusText;
    public string WeaponId => _graph.Weapon?.ID ?? string.Empty;
    public EditorViewport View => _view;
    public OverlayPen Pen => _view.Pen;
    /// <summary>The segment the stage is playing (-1 when idle).</summary>
    public int CurrentSegment { get; private set; } = -1;

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, PreviewOrigin, "EditorOverlayDot") { MaxDistance = 80f };
    }

    public override void Update(float deltaTime)
    {
        if (_screens.CurrentScreen != ScreenId || !_screens.CurrentRoot.IsAlive())
        {
            if (_root != Entity.Null || _actors.Count > 0) Detach();
            _pending.Clear();
            return;
        }

        if (_root != _screens.CurrentRoot) Attach(_screens.CurrentRoot);

        while (_pending.Count > 0)
        {
            var (action, widget, text) = _pending.Dequeue();
            Handle(action, widget, text);
        }

        _menus.Sync();
        _view.UpdateCamera();
        PickWithMouse();
        Advance(deltaTime);
        DrawGraph();
        SyncLabels();
        if (_uiDirty) RefreshUi();
    }

    // =====================================================================================================
    // Attach / detach / building
    // =====================================================================================================

    private void Attach(Entity root)
    {
        _root = root;
        _overlay = Proto.FindWidget(root, "Overlay");
        _labels = Proto.FindWidget(root, "Labels");
        _status = Proto.FindWidget(root, "StatusLabel");
        _weaponLabel = Proto.FindWidget(root, "WeaponLabel");
        _info = Proto.FindWidget(root, "InfoLabel");
        _fromLabel = Proto.FindWidget(root, "FromLabel");
        _toLabel = Proto.FindWidget(root, "ToLabel");
        _speedLabel = Proto.FindWidget(root, "SpeedLabel");
        _pathLabel = Proto.FindWidget(root, "PathLabel");
        _loopButton = Proto.FindWidget(root, "LoopButton");
        _labelsButton = Proto.FindWidget(root, "LabelsButton");
        _returnsButton = Proto.FindWidget(root, "ReturnsButton");
        _help = Proto.FindWidget(root, "HelpLabel");
        _menus = new EditorDropdowns(Proto, "PoseGraphStyleRow", SetText);
        _styles = _menus.Add("pg:styles", "StyleDropdown", () => _weapons, () => _weaponIndex,
            index => LoadWeapon(_weapons[index]));
        _menus.Attach(root);
        AttachEditing(root);
        _nodeLabels.Clear();
        _edgeLabels.Clear();

        _view.PlaceStage(PreviewOrigin);
        _view.EnsureCamera();
        RefreshWeapons();
        string current = _graph.Weapon?.ID ?? DefaultWeapon;
        _weaponIndex = Math.Max(0, _weapons.IndexOf(_weapons.Contains(current) ? current : DefaultWeapon));
        if (_weapons.Count > 0) LoadWeapon(_weapons[_weaponIndex]);
        else SetStatus("No melee weapon with moves is loaded (Assets/Prototypes/Combat/Weapons/).");
        FrameGraph();
    }

    private void Detach()
    {
        DespawnActors();
        _menus?.Detach();
        DetachEditing();
        _view.Close();
        _root = _overlay = _labels = _status = _weaponLabel = _info = _fromLabel = _toLabel = _speedLabel = _pathLabel = _loopButton = _labelsButton = _returnsButton = _help = Entity.Null;
        _nodeLabels.Clear();
        _edgeLabels.Clear();
        _playing = false;
    }

    private void RefreshWeapons()
    {
        _weapons.Clear();
        foreach (var w in Proto.EnumeratePrototypes<CombatWeaponPrototype>())
            if (!w.IsRanged && w.HasMoves) _weapons.Add(w.ID);
        _weapons.Sort(StringComparer.OrdinalIgnoreCase);
        // Fists (the player's unarmed move map) first.
        if (_weapons.Remove(DefaultWeapon)) _weapons.Insert(0, DefaultWeapon);
    }

    /// <summary>Clinch engage time: the actor prototype's Clinch component, else the component's default.</summary>
    private float EngageTime()
    {
        string? v = _view.PrototypeComponentField(ActorPrototype, "Clinch", "engageTime");
        return v != null && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float t)
            ? t : new ClinchComponent().EngageTime;
    }

    /// <summary>Builds the graph of weapon <paramref name="id"/> from its prototype and stages a character per node.</summary>
    public bool LoadWeapon(string id)
    {
        var weapon = Proto.TryIndex<CombatWeaponPrototype>(id);
        if (weapon == null) { SetStatus($"No combat weapon '{id}'."); return false; }
        string keepFrom = _from >= 0 && _from < _graph.Nodes.Count ? _graph.Nodes[_from].Name : string.Empty;
        string keepTo = _to >= 0 && _to < _graph.Nodes.Count ? _graph.Nodes[_to].Name : string.Empty;
        bool same = _graph.Weapon?.ID == id;

        _graph = PoseGraph.Build(weapon, EngageTime());
        if (_graph.PoseMode && (!same || !_dirty)) TakeSnapshot(weapon);
        _weaponIndex = Math.Max(0, _weapons.IndexOf(id));
        if (PoseGraphLimbs.Sync(weapon, _strikePoses)) _dirty = true;
        SpawnActors();

        _from = same ? (_graph.Node(keepFrom)?.Index ?? -1) : -1;
        _to = same ? (_graph.Node(keepTo)?.Index ?? -1) : -1;
        if (_from < 0)
        {
            // Something to watch straight away: the first starter, played on the stage.
            _from = _graph.OutEdges(_graph.Stance).Where(e => e.Kind == PoseGraphEdgeKind.Start).Select(e => e.To).DefaultIfEmpty(-1).First();
        }
        RebuildPath(play: true);

        int moves = _graph.Nodes.Count(n => n.Kind == PoseGraphNodeKind.Move);
        if (_graph.PoseMode)
        {
            SetStatus($"{id}: pose graph, {_graph.Nodes.Count} poses, {_graph.Edges.Count(e => e.Kind != PoseGraphEdgeKind.Return)} pool links.");
            return true;
        }
        string clinch = _graph.Clinch >= 0 ? $", clinch with {_graph.Nodes.Count(n => n.InClinch && n.Kind == PoseGraphNodeKind.Move)} moves" + (_clinch.Enabled ? "" : " (clinch is off in game)") : "";
        SetStatus($"{id}: {moves} moves, {_graph.Edges.Count} transitions{clinch}.");
        return true;
    }

    private Vector3D<double> World(Vector2 plane, float height = 0f) => _view.Origin + new Vector3D<double>(plane.X, height, plane.Y);

    /// <summary>Where the stage character stands: left of the stance, level with it.</summary>
    private Vector2 StageSpot => new(-PoseGraph.ColumnSpacing * 1.15f, _graph.Stance >= 0 ? _graph.Nodes[_graph.Stance].Position.Y : 0f);

    private void SpawnActors()
    {
        DespawnActors();
        foreach (var node in _graph.Nodes)
        {
            Entity e = _view.SpawnStripped(ActorPrototype, World(node.Position), Quaternion.Identity, out var chains);
            Equip(e, _graph.Weapon, chains);
            _actors.Add(e);
            if (e != Entity.Null) _actorNode[e] = node.Index;
        }
        _stage = _view.SpawnStripped(ActorPrototype, World(StageSpot), Quaternion.Identity, out var stageChains);
        Equip(_stage, _graph.Weapon, stageChains);
        SpawnDummy();

        // The plane itself: a thin, non-colliding brush under the graph and the stage.
        GraphBounds(out Vector2 min, out Vector2 max);
        min -= new Vector2(1.8f);
        max += new Vector2(1.8f);
        _floor = SpawnEntity();
        AddComponent(_floor, new TransformComponent
        {
            Position = World((min + max) * 0.5f, -0.03f),
            Rotation = Quaternion.Identity,
            Scale = Vector3.One,
        });
        AddComponent(_floor, new MapBrushComponent
        {
            Size = new Vector3(max.X - min.X, 0.06f, max.Y - min.Y),
            Color = new Vector4(0.11f, 0.115f, 0.13f, 1f),
            Collide = false,
            Visible = true,
        });
    }

    private void DespawnActors()
    {
        foreach (var e in _actors)
            if (SkeletonHierarchy.IsAlive(e)) DespawnEntity(e);
        _actors.Clear();
        _actorNode.Clear();
        if (SkeletonHierarchy.IsAlive(_stage)) DespawnEntity(_stage);
        _stage = Entity.Null;
        DespawnDummy();
        if (_floor.IsAlive()) DespawnEntity(_floor);
        _floor = Entity.Null;
        foreach (var l in _nodeLabels) if (l.IsAlive()) l.Get<WidgetComponent>().Visible = false;
    }

    private void GraphBounds(out Vector2 min, out Vector2 max)
    {
        min = StageSpot;
        max = StageSpot;
        foreach (var n in _graph.Nodes)
        {
            min = Vector2.Min(min, n.Position);
            max = Vector2.Max(max, n.Position);
        }
    }

    /// <summary>Looks down over the whole plane, leaving room on the left for the panel.</summary>
    public void FrameGraph()
    {
        GraphBounds(out Vector2 min, out Vector2 max);
        Vector2 c = (min + max) * 0.5f;
        Vector2 size = max - min;
        _view.Yaw = 0f;
        _view.Pitch = 1.05f;
        _view.Distance = Math.Clamp(MathF.Max(size.X * 1.25f, size.Y * 1.3f) + 5f, 6f, _view.MaxDistance);
        // Panels on both sides: aim close to the centre.
        _view.FocusOffset = new Vector3(c.X - _view.Distance * 0.02f, 0.4f, c.Y + 1.6f);
    }

    private void FrameStage()
    {
        Vector2 s = StageSpot;
        _view.Yaw = 0.5f;
        _view.Pitch = 0.18f;
        _view.Distance = 3.6f;
        _view.FocusOffset = new Vector3(s.X - 0.5f, 1.0f, s.Y);
    }

    // =====================================================================================================
    // Selection and paths
    // =====================================================================================================

    /// <summary>Picks the start node (and plays the path to the end node, or the move on its own).</summary>
    public void SelectFrom(int node)
    {
        if (node < 0 || node >= _graph.Nodes.Count) return;
        _from = node;
        RebuildPath(play: true);
    }

    /// <summary>Picks the end node (-1 clears it) and plays the quickest path to it.</summary>
    public void SelectTo(int node)
    {
        _to = node >= 0 && node < _graph.Nodes.Count ? node : -1;
        RebuildPath(play: true);
    }

    public bool Select(string from, string? to)
    {
        var a = _graph.Node(from);
        if (a == null) return false;
        _from = a.Index;
        _to = to != null ? _graph.Node(to)?.Index ?? -1 : -1;
        RebuildPath(play: true);
        return true;
    }

    private void RebuildPath(bool play)
    {
        _path = new List<int>();
        _pathFound = false;
        _timeline = new List<PoseGraph.Segment>();
        _uiDirty = true;
        if (_from < 0) { _playing = false; return; }

        int end = _to >= 0 ? _to : _from;
        _pathFound = _graph.TryFindPath(_from, end, out _path);
        if (!_pathFound)
        {
            _playing = false;
            if (_to >= 0 && _to != _from) SetStatus($"No path from {_graph.Nodes[_from].Name} to {_graph.Nodes[_to].Name}.");
            // The stance or the clinch on its own: just hold it.
            _timeline = _graph.BuildTimeline(_from, Array.Empty<int>());
            if (_graph.Nodes[_from].Kind != PoseGraphNodeKind.Move) { _playTime = 0f; _playing = true; }
            return;
        }
        _timeline = _graph.BuildTimeline(_from, _path);
        if (play) { _playTime = 0f; _playing = true; }
        if (_to >= 0 && _to != _from)
            SetStatus($"{_graph.Nodes[_from].Name} to {_graph.Nodes[_to].Name}: {_path.Count} transitions, {_graph.PathTime(_path):0.00} s.");
    }

    private void Advance(float dt)
    {
        CurrentSegment = -1;
        if (_timeline.Count == 0) return;
        float length = PoseGraph.Length(_timeline);
        if (_playing)
        {
            _playTime += dt * Speeds[_speedIndex];
            if (_playTime >= length)
            {
                if (_loop) _playTime = length > 1e-4f ? _playTime % length : 0f;
                else { _playTime = length; _playing = false; }
                _uiDirty = true;
            }
        }
        int seg = PoseGraph.SegmentAt(_timeline, _playTime, out _);
        if (seg != CurrentSegment) _uiDirty = true;
        CurrentSegment = seg;
    }

    // =====================================================================================================
    // Mouse picking
    // =====================================================================================================

    private void PickWithMouse()
    {
        if (Input.IsMouseCapturedByUi || !Input.IsMouseButtonPressed(MouseButton.Left)) return;
        if (!EditorViewport.TryMouseRay(out var origin, out var dir)) return;
        int hit = -1;
        float best = 0.45f;
        for (int i = 0; i < _graph.Nodes.Count; i++)
        {
            float d = RayToUpright(origin, dir, World(_graph.Nodes[i].Position), 1.85f);
            if (d < best) { best = d; hit = i; }
        }
        if (hit < 0) return;
        if (Shift) SelectTo(hit == _to ? -1 : hit);
        else SelectFrom(hit);
    }

    private static bool Shift => Input.IsKeyDownRaw(Key.ShiftLeft) || Input.IsKeyDownRaw(Key.ShiftRight);

    /// <summary>Closest distance (m) between a ray and an upright segment from <paramref name="foot"/> up <paramref name="height"/>.</summary>
    private static float RayToUpright(Vector3D<double> origin, Vector3 dir, Vector3D<double> foot, float height)
    {
        Vector3 w = (origin - foot).ToFloat();
        Vector3 u = Vector3.UnitY;
        float a = Vector3.Dot(dir, dir), b = Vector3.Dot(dir, u), c = 1f, d = Vector3.Dot(dir, w), e = Vector3.Dot(u, w);
        float den = a * c - b * b;
        float s = den > 1e-6f ? (b * e - c * d) / den : 0f;
        s = MathF.Max(0f, s);
        float t = Math.Clamp((e + b * s) / c, 0f, height);
        s = MathF.Max(0f, (t * b - d) / a);
        return (w + dir * s - u * t).Length();
    }

    // =====================================================================================================
    // Actions
    // =====================================================================================================

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("pg:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith("pg:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    /// <summary>Runs an editor action by name (buttons and tests use the same path).</summary>
    public void Handle(string action, Entity widget = default, string text = "")
    {
        _uiDirty = true;
        if (HandleEdit(action, text)) return;
        int n = _graph.Nodes.Count;
        switch (action)
        {
            case "pg:styles": _menus.Toggle(_styles); break;
            case "pg:style-pick": _menus.PickFromRow(widget); break;
            case "pg:weapon-prev":
            case "pg:weapon-next":
                RefreshWeapons();
                if (_weapons.Count == 0) break;
                _weaponIndex = (_weaponIndex + (action.EndsWith("next") ? 1 : -1) + _weapons.Count) % _weapons.Count;
                LoadWeapon(_weapons[_weaponIndex]);
                FrameGraph();
                break;
            case "pg:reload":
                RefreshWeapons();
                if (_graph.Weapon != null) LoadWeapon(_graph.Weapon.ID);
                break;
            case "pg:node":
            case "pg:node-to":
                if (!widget.IsAlive() || !widget.Has<ListRowComponent>()) break;
                int index = widget.Get<ListRowComponent>().Index;
                if (action == "pg:node-to" || Shift) SelectTo(index == _to ? -1 : index);
                else SelectFrom(index);
                break;
            case "pg:from-prev":
            case "pg:from-next":
                if (n > 0) SelectFrom(((_from < 0 ? 0 : _from) + (action.EndsWith("next") ? 1 : -1) + n) % n);
                break;
            case "pg:to-prev":
            case "pg:to-next":
                // Steps through "(none)" too.
                if (n > 0) SelectTo(((_to + 1 + (action.EndsWith("next") ? 1 : -1) + n + 1) % (n + 1)) - 1);
                break;
            case "pg:play":
                if (_timeline.Count == 0) RebuildPath(play: true);
                _playTime = 0f;
                _playing = _timeline.Count > 0;
                break;
            case "pg:stop":
                _playing = false;
                _playTime = 0f;
                break;
            case "pg:loop":
                _loop = !_loop;
                break;
            case "pg:speed-prev":
                _speedIndex = Math.Max(0, _speedIndex - 1);
                break;
            case "pg:speed-next":
                _speedIndex = Math.Min(Speeds.Length - 1, _speedIndex + 1);
                break;
            case "pg:labels":
                _labelMode = (LabelMode)(((int)_labelMode + 1) % 3);
                break;
            case "pg:returns":
                _showReturns = !_showReturns;
                break;
            case "pg:frame":
                FrameGraph();
                break;
            case "pg:frame-stage":
                FrameStage();
                break;
        }
    }

    // =====================================================================================================
    // Panel
    // =====================================================================================================

    private void RefreshUi()
    {
        _uiDirty = false;
        SetText(_status, _statusText);
        SetText(_weaponLabel, _weapons.Count > 0 ? _weapons[Math.Clamp(_weaponIndex, 0, _weapons.Count - 1)] : "(none)");
        SetText(_fromLabel, _from >= 0 && _from < _graph.Nodes.Count ? _graph.Nodes[_from].Name : "(click a character)");
        SetText(_toLabel, _to >= 0 && _to < _graph.Nodes.Count ? _graph.Nodes[_to].Name : "(none: shift+click)");
        SetText(_speedLabel, $"{Speeds[_speedIndex]:0.##}x");
        SetText(_loopButton, _loop ? "Loop: on" : "Loop: off");
        SetText(_labelsButton, _labelMode switch { LabelMode.All => "Labels: all", LabelMode.None => "Labels: off", _ => "Labels: sel" });
        SetText(_returnsButton, _showReturns ? "Returns: on" : "Returns: off");
        SetText(_info, InfoText());
        SetText(_edgeLabel, EdgeText());
        SetText(_penaltyLabel, _graph.Weapon is { } pw ? $"Moveset penalty: {pw.MovesetPenalty} (until proficient)" : "");
        RefreshNodesUi();
        SetText(_saveButton, _dirty ? "Save to YAML *" : "Save to YAML");
        SetText(_help, (_graph.PoseMode
                ? "under each name: stage, seconds into it   green = from the guard, blue = pool link, purple = windup carries into its strike, dashed = back when nothing is pressed"
                : "under each name: windup / strike / recovery (s)   green = from stance, blue = link, grey = back to stance, orange = clinch")
            + "\nLMB: pick start   Shift+LMB: pick end (then Connect / set its time)   RMB drag: orbit   MMB: pan   wheel: zoom");
        SetText(_pathLabel, PathText());
    }

    private string InfoText()
    {
        if (_from < 0 || _from >= _graph.Nodes.Count) return "Click a character to select it.";
        var node = _graph.Nodes[_from];
        var sb = new StringBuilder();
        if (_graph.PoseMode && node.Move != null)
        {
            var p = node.Move;
            sb.Append($"{p.Name}  ({p.Stage})\n");
            sb.Append($"pose {p.Pose.Id}\n");
            if (p.Stage != PoseStage.Guard) sb.Append($"time into it {p.Time:0.00} s{(p.Stage is PoseStage.Strike or PoseStage.Recovery ? $"  hold {p.Hold:0.00} s" : "")}\n");
            if (p.Stage == PoseStage.Windup) sb.Append($"limb {p.Limb}\n");
            if (p.Stage == PoseStage.Strike) sb.Append($"limb {p.Limb}  aim {(string.IsNullOrEmpty(p.Aim) ? "-" : p.Aim)}  power {p.Power:0.##}\n");
            if (p.Stage is PoseStage.Strike or PoseStage.Recovery) sb.Append($"nothing pressed: back to {p.ReturnTo}\n");
            var pool = _graph.OutEdges(node.Index).Where(e => e.Kind != PoseGraphEdgeKind.Return).Select(e => $"{_graph.Nodes[e.To].Name} {e.Time:0.00}").ToList();
            sb.Append(pool.Count > 0 ? "pool: " + string.Join(", ", pool) : "pool: (empty)");
            return sb.ToString().TrimEnd();
        }
        if (node.Move == null)
        {
            sb.Append(node.Kind == PoseGraphNodeKind.Clinch ? "The clinch (locked up)\n" : "Guard stance\n");
            sb.Append($"pose {GuardPose}\n");
        }
        else
        {
            var m = node.Move;
            var (w, a, r) = AttackChain.Timing(m);
            string tier = m.Clinch ? $"clinch {m.Kind}" : m.Tier == MoveTier.Auto ? (m.Start ? "Starter" : "Chain") : m.Tier.ToString();
            sb.Append($"{m.Name}  ({tier}, {m.Input}{(m.Direction != MoveDirection.Any ? " + " + m.Direction : "")})\n");
            sb.Append($"windup {w:0.00}  strike {a:0.00}  recov {r:0.00}\n");
            sb.Append($"limb {m.Limb}  height {m.Height}  power {m.Power:0.##}\n");
            if (m.HasChain) sb.Append($"chain: {string.Join(" > ", m.Steps.Select(s => s.Pose.Id))}\n");
            else
            {
                if (m.Upper != null) sb.Append($"upper {m.Upper.Windup.Id} > {m.Upper.Strike.Id}\n");
                if (m.Lower != null) sb.Append($"legs  {m.Lower.Windup.Id} > {m.Lower.Strike.Id}\n");
            }
            if (m.HasRange) sb.Append($"range {m.MinRange:0.##}-{m.MaxRange:0.##} m\n");
        }
        var outs = _graph.OutEdges(node.Index).Where(e => e.Kind != PoseGraphEdgeKind.Return).Select(e => $"{_graph.Nodes[e.To].Name} {e.Time:0.00}").ToList();
        if (outs.Count > 0) sb.Append("next: ").Append(string.Join(", ", outs));
        return sb.ToString().TrimEnd();
    }

    private string PathText()
    {
        if (_from < 0) return string.Empty;
        if (_to >= 0 && !_pathFound) return $"No path from {_graph.Nodes[_from].Name} to {_graph.Nodes[_to].Name}.";
        var sb = new StringBuilder();
        int playingEdge = CurrentSegment >= 0 && CurrentSegment < _timeline.Count ? _timeline[CurrentSegment].Edge : -2;
        if (_path.Count == 0)
        {
            sb.Append(_graph.Nodes[_from].Kind == PoseGraphNodeKind.Move ? $"{_graph.Nodes[_from].Name} on its own\n" : $"{_graph.Nodes[_from].Name} (hold)\n");
        }
        foreach (int ei in _path.Take(7))
        {
            var e = _graph.Edges[ei];
            sb.Append(ei == playingEdge ? "> " : "  ");
            sb.Append($"{_graph.Nodes[e.From].Name} > {_graph.Nodes[e.To].Name}  {e.Time:0.00} s\n");
        }
        if (_path.Count > 7) sb.Append($"  ... {_path.Count - 7} more\n");
        float total = PoseGraph.Length(_timeline);
        sb.Append($"path {_graph.PathTime(_path):0.00} s, played {total:0.00} s (with rest)\n");
        if (CurrentSegment >= 0 && CurrentSegment < _timeline.Count)
        {
            var s = _timeline[CurrentSegment];
            sb.Append($"now: {_graph.Nodes[s.Node].Name} {s.Phase.ToString().ToLowerInvariant()}  t={_playTime:0.00}");
        }
        return sb.ToString().TrimEnd();
    }

    private void SetStatus(string text)
    {
        _statusText = text;
        _uiDirty = true;
        LogInfo(text);
    }

    private static void SetText(Entity widget, string text)
    {
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>())
            widget.Get<WidgetTextComponent>().Text = text;
    }
}
