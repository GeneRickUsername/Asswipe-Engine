using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Asswipe.Systems.IK;
using Silk.NET.Maths;
using Prop = Asswipe.Client.Systems.UI.PropertyTable.Row;
using Asswipe.Client.Graphics.Overlay;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Drives the "ConstraintsEditor" screen (Editor Selector > IK Constraints Editor).
///
/// <para>Loads an entity prototype with a <see cref="FabrikChainSourceComponent"/> into an isolated preview and edits
/// its IK settings: per-joint limits (<see cref="IKBoneConstraint"/>: none, cone or hinge with axis, min/max angle and
/// twist) and the chains themselves: add or remove a chain, pick its effector bone, its source bone or how many parents
/// it climbs, and its solver tuning. Chains carry no pole vector: middle joints bend about their hinge axis, or keep the
/// plane the animated pose gives them.</para>
///
/// <para>Live preview: the selected chain is the only one solved on the preview, by the real
/// <see cref="FABRIKSolverSystem"/>, with the working constraint list plugged straight into the preview's component, so
/// every edit shows next frame. The target can be dragged with the shared <see cref="TransformGizmo"/> or swept
/// automatically (orbit around the chain root, reach in and out, or a bend sweep that turns the target past the selected
/// joint's limits); sweeps can be paused and scrubbed. The solver's own record of each solve
/// (<see cref="FABRIKSolverSystem.ChainSolveRecord"/>) drives the overlay: the allowed hinge arc and axis or cone rim at
/// each joint, the measured joint angle and whether it sits on a limit, the solved bend axis, the reach radius and how far the
/// effector ended from the target.</para>
///
/// <para>Save patches the prototype YAML that defines the component (<see cref="IkConstraintAuthoring"/>) and refreshes
/// the loaded prototype, so characters spawned afterwards use the new limits.</para>
///
/// Runs at Main / -60 like the other editors (before animation evaluation and the solver).
/// </summary>
public sealed class ConstraintsEditorSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private AnimationEvaluationSystem _evaluation = default!;
    [Dependency] private FABRIKSolverSystem _solver = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    public const string ScreenId = "ConstraintsEditor";
    public const string DefaultPrototype = "PlayerEntity";
    public static readonly Vector3D<double> PreviewOrigin = new(0.0, 5400.0, 0.0);

    public enum TargetMode { Free, Orbit, Reach, Bend }

    private const float SweepPeriod = 4f;
    private const float BendOvershootDegrees = 30f;

    private static readonly Vector4 BoneColor = new(0.75f, 0.75f, 0.8f, 0.35f);
    private static readonly Vector4 ChainColor = new(0.35f, 0.9f, 1f, 1f);
    private static readonly Vector4 JointNoneColor = new(0.8f, 0.8f, 0.85f, 0.9f);
    private static readonly Vector4 JointHingeColor = new(1f, 0.35f, 0.9f, 1f);
    private static readonly Vector4 JointConeColor = new(0.3f, 0.75f, 1f, 1f);
    private static readonly Vector4 SelectedColor = new(1f, 0.78f, 0.25f, 1f);
    private static readonly Vector4 RangeColor = new(0.35f, 1f, 0.45f, 0.95f);
    private static readonly Vector4 ReferenceColor = new(0.85f, 0.85f, 0.9f, 0.55f);
    private static readonly Vector4 ChildFreeColor = new(1f, 1f, 1f, 0.95f);
    private static readonly Vector4 ChildLimitColor = new(1f, 0.25f, 0.2f, 1f);
    private static readonly Vector4 BendAxisColor = new(1f, 0.55f, 0.15f, 0.95f);
    private static readonly Vector4 ReachColor = new(0.8f, 0.8f, 0.9f, 0.3f);
    private static readonly Vector4 TargetColor = new(1f, 0.85f, 0.2f, 1f);
    private static readonly Vector4 ReachedColor = new(0.35f, 1f, 0.45f, 0.9f);
    private static readonly Vector4 MissColor = new(1f, 0.35f, 0.3f, 0.9f);
    private static readonly Vector4 SweepPathColor = new(1f, 0.85f, 0.2f, 0.35f);

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;


    /// <summary>A chain as resolved from the rest pose: joint names root -> effector, rest positions in the rig frame.</summary>
    private sealed class ChainInfo
    {
        public readonly List<string> Joints = new();
        public readonly List<Vector3> Rest = new();
        public float Length;
    }

    private EditorViewport _view = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null;
    private PropertyTable? _table;
    private Entity _status, _protoLabel, _chainLabel, _jointLabel, _propTable, _stepButton, _readout, _modeLabel, _pauseButton, _scrubLabel;

    private readonly List<string> _protoIds = new();
    private int _protoIndex;
    private bool _rigReady;
    private readonly Dictionary<string, Entity> _boneLookup = new(StringComparer.Ordinal);
    private readonly List<Entity> _allBones = new();

    private List<FabrikChainSpec> _chains = new();
    /// <summary>Per chain, the effector bone it had in the prototype when loaded (null = added here), so Save patches the right item.</summary>
    private readonly List<string?> _chainOrigins = new();
    private List<IKBoneConstraint> _constraints = new();
    private readonly List<ChainInfo> _chainInfo = new();
    private int _chain;
    private int _joint = 1;
    private readonly List<Prop> _props = new();
    private int _propIndex;
    private bool _coarse;
    private bool _dirty;
    private string _statusText = string.Empty;
    private bool _uiDirty = true;

    private TargetMode _mode = TargetMode.Free;
    private Vector3 _target;        // rig frame, metres
    private Quaternion _targetRot = Quaternion.Identity; // rig frame: the end bone's rotation the target asks for
    private bool _useRotation = true;
    private float _sweepT;
    private bool _paused;
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();

    /// <summary>Move handle on the target (axes are world axes; rotation is not used by the solver here).</summary>
    public TransformGizmo Gizmo { get; } = new() { ShowRotate = true, Local = true };

    /// <summary>The rotation the target asks of the end bone, in the rig frame (when <see cref="UseTargetRotation"/>).</summary>
    public Quaternion TargetRotationLocal { get => _targetRot; set { _targetRot = Quaternion.Normalize(value); _uiDirty = true; } }
    public bool UseTargetRotation { get => _useRotation; set { _useRotation = value; RebuildProps(); } }

    // --- Tests and tools ---
    public Entity PreviewEntity => _view?.Preview ?? Entity.Null;
    public bool RigReady => _rigReady;
    public IReadOnlyList<FabrikChainSpec> Chains => _chains;
    public IReadOnlyList<IKBoneConstraint> Constraints => _constraints;
    public int SelectedChain => _chain;
    public string SelectedJointName => JointName(_joint);
    public TargetMode Mode => _mode;
    public float SweepPhase => _sweepT;
    public bool Paused => _paused;
    public string StatusText => _statusText;
    public bool Dirty => _dirty;
    public OverlayPen OverlayPen => _view.Pen;
    /// <summary>The solver's record of the selected chain's latest solve (null before the first).</summary>
    public FABRIKSolverSystem.ChainSolveRecord? Record => _solver.WatchedRig == _view?.Preview && _solver.WatchedChains.Count > 0 ? _solver.WatchedChains[0] : null;

    /// <summary>Where the target is, in the rig frame (metres). Setting it switches to free mode.</summary>
    public Vector3 TargetLocal
    {
        get => _target;
        set { _target = value; _mode = TargetMode.Free; _uiDirty = true; }
    }

    /// <summary>Starts a sweep paused at <paramref name="phase"/> (0..1): the same as picking the mode and scrubbing.</summary>
    public void SetSweep(TargetMode mode, float phase)
    {
        _mode = mode;
        _sweepT = Wrap(phase);
        _paused = mode != TargetMode.Free;
        _uiDirty = true;
    }

    /// <summary>Selects a joint of the current chain by bone name.</summary>
    public bool SelectJoint(string bone)
    {
        for (int i = 0; i < JointCount; i++)
        {
            if (JointName(i) != bone) continue;
            _joint = i;
            RebuildProps();
            return true;
        }
        return false;
    }

    /// <summary>Selects the property named <paramref name="name"/> (the panel's setting row).</summary>
    public bool SelectProp(string name)
    {
        int i = _props.FindIndex(p => p.Name == name);
        if (i >= 0) { _propIndex = i; _uiDirty = true; }
        return i >= 0;
    }

    public string SelectedProp => _propIndex >= 0 && _propIndex < _props.Count ? _props[_propIndex].Name : string.Empty;
    public string SelectedValue => _propIndex >= 0 && _propIndex < _props.Count ? _props[_propIndex].Show() : string.Empty;
    public string ReadoutText => _readout.IsAlive() && _readout.Has<WidgetTextComponent>() ? _readout.Get<WidgetTextComponent>().Text ?? string.Empty : string.Empty;

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, PreviewOrigin, "EditorOverlayDot");
    }

    public override void Update(float deltaTime)
    {
        if (_screens.CurrentScreen != ScreenId || !_screens.CurrentRoot.IsAlive())
        {
            if (_root != Entity.Null || _view.Preview != Entity.Null) Detach();
            _pending.Clear();
            return;
        }

        if (_root != _screens.CurrentRoot) Attach(_screens.CurrentRoot);

        while (_pending.Count > 0)
        {
            var (action, widget, text) = _pending.Dequeue();
            Handle(action, widget, text);
        }

        if (SkeletonHierarchy.IsAlive(_view.Preview) && !_rigReady) TryInitializeRig();

        _view.UpdateCamera(blockMouse: Gizmo.Dragging);
        if (_rigReady)
        {
            UpdateTarget(deltaTime);
            WriteChain();
        }
        DrawOverlay();

        _uiDirty |= _rigReady; // readouts follow the live solve
        if (_uiDirty) RefreshUi();
        _table?.Sync(_propTable, _props, _propIndex, _interaction.FocusedWidget);
    }

    // =====================================================================================================
    // Attach / detach / loading
    // =====================================================================================================

    private void Attach(Entity root)
    {
        _root = root;
        _overlay = Proto.FindWidget(root, "Overlay");
        _status = Proto.FindWidget(root, "StatusLabel");
        _protoLabel = Proto.FindWidget(root, "ProtoLabel");
        _chainLabel = Proto.FindWidget(root, "ChainLabel");
        _jointLabel = Proto.FindWidget(root, "JointLabel");
        _propTable = Proto.FindWidget(root, "PropTable");
        (_table ??= new PropertyTable(Proto, "ik", visibleRows: 16)).Detach();
        _stepButton = Proto.FindWidget(root, "StepButton");
        _readout = Proto.FindWidget(root, "ReadoutLabel");
        _modeLabel = Proto.FindWidget(root, "ModeLabel");
        _pauseButton = Proto.FindWidget(root, "PauseButton");
        _scrubLabel = Proto.FindWidget(root, "ScrubLabel");

        _protoIds.Clear();
        foreach (var id in _view.MeshPrototypeIds())
        {
            var proto = Proto.TryGetEntityPrototype(id);
            if (proto != null && proto.Components.Keys.Any(k => string.Equals(k, IkConstraintAuthoring.ComponentName, StringComparison.OrdinalIgnoreCase)))
                _protoIds.Add(id);
        }
        _view.PlaceStage(PreviewOrigin);
        _view.EnsureCamera();

        string initial = _view.PreviewPrototype.Length > 0 && _protoIds.Contains(_view.PreviewPrototype) ? _view.PreviewPrototype
            : _protoIds.Contains(DefaultPrototype) ? DefaultPrototype
            : _protoIds.FirstOrDefault() ?? string.Empty;

        if (initial.Length > 0) LoadPrototype(initial);
        else SetStatus("No entity prototype with a mesh and a FabrikChainSource component is loaded.");
        _uiDirty = true;
    }

    private void Detach()
    {
        if (_solver.WatchedRig == _view.Preview) _solver.WatchedRig = Entity.Null;
        _view.Close();
        _root = _overlay = _status = _protoLabel = _chainLabel = _jointLabel = _propTable = _stepButton = _readout = _modeLabel = _pauseButton = _scrubLabel = Entity.Null;
        _rigReady = false;
    }

    /// <summary>Spawns <paramref name="id"/> and starts editing its chains and constraints (unsaved edits are dropped).</summary>
    public void LoadPrototype(string id)
    {
        if (!_view.LoadPreview(id, out string error)) { SetStatus(error); return; }
        _protoIndex = Math.Max(0, _protoIds.IndexOf(id));
        _rigReady = false;
        _boneLookup.Clear();
        _allBones.Clear();
        _chainInfo.Clear();

        // Working copies. The preview keeps its component; its chain list and constraint list are ours from now on.
        _chains = new List<FabrikChainSpec>();
        _chainOrigins.Clear();
        foreach (var spec in _view.AuthoredChains)
        {
            _chainOrigins.Add(spec.EndEffectorBone);
            var copy = spec;
            copy.IsResolved = false;
            copy.ResolvedEntities = null;
            _chains.Add(copy);
        }
        var preview = _view.Preview;
        _constraints = preview.Has<FabrikChainSourceComponent>() ? IkConstraintAuthoring.Clone(preview.Get<FabrikChainSourceComponent>().Constraints) : new List<IKBoneConstraint>();
        if (preview.Has<FabrikChainSourceComponent>()) preview.Get<FabrikChainSourceComponent>().Constraints = _constraints;
        _solver.WatchedRig = preview;

        _chain = 0;
        _joint = 1;
        _dirty = false;
        _mode = TargetMode.Free;
        _sweepT = 0f;
        RebuildProps();
        SetStatus(_chains.Count > 0 ? $"Loading '{id}'..." : $"'{id}' has no IK chains.");
    }

    private void TryInitializeRig()
    {
        if (_evaluation.GetRestPose(_view.Preview) == null) return;
        SkeletonHierarchy.BuildBoneNameMap(_view.Preview, _boneLookup);
        _allBones.Clear();
        SkeletonHierarchy.CollectSubtree(_view.Preview, _allBones, includeRoot: false, bonesOnly: true);

        var frame = PoseAuthoring.GetRigFrame(_view.Preview);
        _chainInfo.Clear();
        foreach (var spec in _chains) _chainInfo.Add(ResolveRest(spec, frame));
        _rigReady = true;
        SelectChain(Math.Clamp(_chain, 0, Math.Max(0, _chains.Count - 1)));

        int unresolved = _chainInfo.Count(c => c.Joints.Count < 2);
        SetStatus($"{_view.PreviewPrototype}: {_chains.Count} chains, {_constraints.Count} joint limits" + (unresolved > 0 ? $" ({unresolved} chains could not be resolved)" : "") + ".");
    }

    /// <summary>Walks parents from the effector to the source bone (as the solver does) on the rest pose.</summary>
    private ChainInfo ResolveRest(in FabrikChainSpec spec, PoseAuthoring.RigFrame frame)
    {
        var info = new ChainInfo();
        if (string.IsNullOrEmpty(spec.EndEffectorBone) || !_boneLookup.TryGetValue(spec.EndEffectorBone, out var current)) return info;
        bool hasSource = !string.IsNullOrWhiteSpace(spec.SourceBone);
        int maxHops = hasSource || spec.MaxChainLength <= 0 ? 16 : spec.MaxChainLength; // as the solver: a source bone wins
        var bones = new List<Entity>();
        for (int hop = 0; hop <= maxHops && SkeletonHierarchy.IsAlive(current) && current != _view.Preview; hop++)
        {
            bones.Add(current);
            if (hasSource && current.Has<BoneComponent>() && current.Get<BoneComponent>().BoneName == spec.SourceBone) break;
            if (!SkeletonHierarchy.TryGetParent(current, out var parent) || bones.Contains(parent)) break;
            current = parent;
        }
        if (spec.HoldSource && bones.Count > 2) bones.RemoveAt(bones.Count - 1); // held source: as the solver
        bones.Reverse();
        foreach (var b in bones)
        {
            info.Joints.Add(b.Has<BoneComponent>() ? b.Get<BoneComponent>().BoneName ?? string.Empty : string.Empty);
            info.Rest.Add(frame.ToLocal(SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation()));
        }
        for (int i = 1; i < info.Rest.Count; i++) info.Length += Vector3.Distance(info.Rest[i - 1], info.Rest[i]);
        return info;
    }

    // =====================================================================================================
    // Actions
    // =====================================================================================================

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("ik:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith("ik:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    /// <summary>The property table (tests).</summary>
    public PropertyTable? Table => _table;

    /// <summary>Runs an editor action by name (buttons and tests use the same path).</summary>
    public void Handle(string action, Entity widget = default, string text = "")
    {
        _uiDirty = true;
        if (_table != null && _table.TryHandle(action, widget, text, _props, out int row, out bool changed))
        {
            string name = _props[row].Name;
            _propIndex = row;
            if (changed)
            {
                _dirty = true;
                RebuildProps(); // the limit type changes the property list
                _propIndex = Math.Max(0, _props.FindIndex(p => p.Name == name));
            }
            return;
        }
        int dir = action.EndsWith("next", StringComparison.Ordinal) || action.EndsWith("inc", StringComparison.Ordinal) ? 1 : -1;
        switch (action)
        {
            case "ik:proto-prev":
            case "ik:proto-next":
                if (_protoIds.Count == 0) break;
                _protoIndex = (_protoIndex + dir + _protoIds.Count) % _protoIds.Count;
                LoadPrototype(_protoIds[_protoIndex]);
                break;

            case "ik:chain-prev":
            case "ik:chain-next":
                if (_chains.Count == 0) break;
                SelectChain((_chain + dir + _chains.Count) % _chains.Count);
                break;

            case "ik:chain-add":
                AddChain();
                break;

            case "ik:chain-remove":
                RemoveChain();
                break;

            case "ik:joint-prev":
            case "ik:joint-next":
            {
                // Every link of the chain takes a limit: source, middle joints and end.
                int n = JointCount;
                if (n == 0) break;
                _joint = (Math.Clamp(_joint, 0, n - 1) + dir + n) % n;
                RebuildProps();
                break;
            }

            case "ik:prop-prev":
            case "ik:prop-next":
                if (_props.Count == 0) break;
                _propIndex = (_propIndex + dir + _props.Count) % _props.Count;
                break;

            case "ik:val-dec":
            case "ik:val-inc":
            {
                if (_propIndex < 0 || _propIndex >= _props.Count) break;
                string current = _props[_propIndex].Name;
                _props[_propIndex].Step(dir);
                _dirty = true;
                RebuildProps(); // the limit type changes the property list
                _propIndex = Math.Max(0, _props.FindIndex(p => p.Name == current));
                break;
            }

            case "ik:step":
                _coarse = !_coarse;
                break;

            case "ik:mode-prev":
            case "ik:mode-next":
            {
                var modes = Enum.GetValues<TargetMode>();
                _mode = modes[(Array.IndexOf(modes, _mode) + dir + modes.Length) % modes.Length];
                _sweepT = 0f;
                SetStatus(_mode switch
                {
                    TargetMode.Free => "Drag the gizmo to move the target.",
                    TargetMode.Orbit => "Orbit: the target circles the chain root in the bend plane.",
                    TargetMode.Reach => "Reach: the target moves from close in to past full reach and back.",
                    _ => $"Bend: the target turns about '{JointName(BendJoint())}' from {BendRangeText()}."
                });
                break;
            }

            case "ik:pause":
                _paused = !_paused;
                break;

            case "ik:scrub-prev":
            case "ik:scrub-next":
                _paused = true;
                _sweepT = Wrap(_sweepT + dir * (_coarse ? 0.1f : 0.025f));
                break;

            case "ik:target-reset":
                ResetTarget();
                break;

            case "ik:revert":
                LoadPrototype(_view.PreviewPrototype);
                break;

            case "ik:save":
                Save();
                break;
        }
    }

    private int JointCount => _chain >= 0 && _chain < _chainInfo.Count ? _chainInfo[_chain].Joints.Count : 0;

    private string JointName(int index) =>
        _chain >= 0 && _chain < _chainInfo.Count && index >= 0 && index < _chainInfo[_chain].Joints.Count ? _chainInfo[_chain].Joints[index] : string.Empty;

    /// <summary>Makes chain <paramref name="index"/> the one solved on the preview and frames it.</summary>
    public void SelectChain(int index)
    {
        if (index < 0 || index >= _chains.Count) return;
        _chain = index;
        var preview = _view.Preview;
        if (SkeletonHierarchy.IsAlive(preview) && preview.Has<FabrikChainSourceComponent>())
        {
            var spec = _chains[index];
            spec.IsResolved = false;
            spec.ResolvedEntities = null;
            preview.Get<FabrikChainSourceComponent>().Chains = new List<FabrikChainSpec> { spec };
        }

        // Start on the first joint with a limit (the knee/elbow), else the first middle joint.
        int n = JointCount;
        _joint = n > 2 ? 1 : 0;
        for (int i = 1; i < n - 1; i++)
            if (FindConstraint(JointName(i)) >= 0) { _joint = i; break; }

        if (_rigReady && index < _chainInfo.Count && _chainInfo[index].Rest.Count > 0)
        {
            var info = _chainInfo[index];
            Vector3 mid = Vector3.Zero;
            foreach (var p in info.Rest) mid += p;
            _view.FocusOffset = mid / info.Rest.Count;
            _view.Distance = Math.Clamp(info.Length * 2.6f, 1.2f, 4f);
            _view.Yaw = info.Rest[0].X >= 0f ? 1.1f : -1.1f; // from the chain's side
            _view.Pitch = 0.12f;
        }
        ResetTarget();
        RebuildProps();
    }

    private void ResetTarget()
    {
        _target = _chain < _chainInfo.Count && _chainInfo[_chain].Rest.Count > 0 ? _chainInfo[_chain].Rest[^1] : Vector3.Zero;
        _sweepT = 0f;
        // The target starts with the end bone's current rotation, so turning it on changes nothing until it is turned.
        _targetRot = Quaternion.Identity;
        if (_chain < _chains.Count && SkeletonHierarchy.IsAlive(_view.Preview) && _boneLookup.TryGetValue(_chains[_chain].EndEffectorBone, out var end) && SkeletonHierarchy.IsAlive(end))
        {
            var frame = PoseAuthoring.GetRigFrame(_view.Preview);
            _targetRot = Quaternion.Normalize(Quaternion.Concatenate(FABRIKSolverSystem.ComputeWorldRotation(end), Quaternion.Inverse(frame.Rotation)));
        }
    }

    private void Save()
    {
        if (string.IsNullOrEmpty(_view.PreviewPrototype)) { SetStatus("Nothing loaded."); return; }
        try
        {
            string path = IkConstraintAuthoring.Save(_view.PreviewPrototype, _chains, _constraints, out string definingId, out string text, _chainOrigins);
            bool reloaded = Proto.ReloadEntityComponent(definingId, IkConstraintAuthoring.ComponentName, text);
            _dirty = false;
            for (int i = 0; i < _chains.Count && i < _chainOrigins.Count; i++) _chainOrigins[i] = _chains[i].EndEffectorBone;
            string where = string.Equals(definingId, _view.PreviewPrototype, StringComparison.OrdinalIgnoreCase) ? "" : $" (inherited from '{definingId}')";
            SetStatus($"Saved {_constraints.Count} joint limits and {_chains.Count} chains{where} to {path}" + (reloaded ? "" : " (restart to reload)"));
        }
        catch (Exception ex)
        {
            LogError($"Saving IK constraints for '{_view.PreviewPrototype}' failed: {ex.Message}");
            SetStatus($"Save failed: {ex.Message}");
        }
    }

    // =====================================================================================================
    // Properties
    // =====================================================================================================

    private int FindConstraint(string bone) => _constraints.FindIndex(c => string.Equals(c.BoneName, bone, StringComparison.Ordinal));

    private IKBoneConstraint GetConstraint(string bone)
    {
        int i = FindConstraint(bone);
        return i >= 0 ? _constraints[i] : new IKBoneConstraint { BoneName = bone, Type = IKConstraintType.None, HingeAxis = Vector3.UnitX };
    }

    private void SetConstraint(IKBoneConstraint c)
    {
        int i = FindConstraint(c.BoneName);
        if (c.Type == IKConstraintType.None) { if (i >= 0) _constraints.RemoveAt(i); return; }
        if (i >= 0) _constraints[i] = c;
        else _constraints.Add(c);
    }

    private void EditJoint(Func<IKBoneConstraint, IKBoneConstraint> edit)
    {
        string bone = JointName(_joint);
        if (bone.Length == 0) return;
        SetConstraint(edit(GetConstraint(bone)));
    }

    private void EditChain(Func<FabrikChainSpec, FabrikChainSpec> edit)
    {
        if (_chain < 0 || _chain >= _chains.Count) return;
        _chains[_chain] = edit(_chains[_chain]);
    }

    private delegate void BoneSetter(ref FabrikChainSpec spec, string bone);

    private static string Or(string? v, string fallback) => string.IsNullOrEmpty(v) ? fallback : v;

    /// <summary>Edits which bones the selected chain spans, then resolves it again on the rest pose and re-solves it.</summary>
    private void EditChainBones(Func<FabrikChainSpec, FabrikChainSpec> edit)
    {
        if (_chain < 0 || _chain >= _chains.Count) return;
        var s = edit(_chains[_chain]);
        s.IsResolved = false;
        s.ResolvedEntities = null;
        _chains[_chain] = s;
        RefreshChain(_chain);
    }

    /// <summary>
    /// After the effector changes: a source bone that is no longer above it would leave a chain that cannot be resolved
    /// (the solver skips it, so the chain looked dead). Drop it back to climbing by hops and say so.
    /// </summary>
    private FabrikChainSpec KeepSourceAbove(FabrikChainSpec s)
    {
        if (string.IsNullOrEmpty(s.SourceBone) || SourceChoices(s.EndEffectorBone).Contains(s.SourceBone)) return s;
        SetStatus($"'{s.SourceBone}' is not above '{s.EndEffectorBone}': the chain climbs by hops now. Pick a new source bone.");
        s.SourceBone = string.Empty;
        if (s.MaxChainLength <= 0) s.MaxChainLength = 2;
        return s;
    }

    private bool TrySetBone(string text, List<string> choices, BoneSetter set)
    {
        string t = text.Trim();
        string? match = t.Length == 0 || t == "-" ? string.Empty : choices.FirstOrDefault(b => string.Equals(b, t, StringComparison.OrdinalIgnoreCase));
        if (match == null) { SetStatus($"No bone '{t}' here."); return false; }
        EditChainBones(s => { set(ref s, match); return s; });
        return true;
    }

    /// <summary>Every bone of the preview's skeleton, in hierarchy order.</summary>
    private List<string> BoneNames()
    {
        var names = new List<string>();
        foreach (var b in _allBones)
            if (b.Has<BoneComponent>() && !string.IsNullOrEmpty(b.Get<BoneComponent>().BoneName)) names.Add(b.Get<BoneComponent>().BoneName!);
        return names;
    }

    /// <summary>"" (climb by hops) and then the effector's ancestors, nearest first.</summary>
    private List<string> SourceChoices(string effector)
    {
        var names = new List<string> { string.Empty };
        if (string.IsNullOrEmpty(effector) || !_boneLookup.TryGetValue(effector, out var current)) return names;
        for (int hop = 0; hop < 32 && SkeletonHierarchy.TryGetParent(current, out var parent) && parent != _view.Preview && parent.Has<BoneComponent>(); hop++)
        {
            names.Add(parent.Get<BoneComponent>().BoneName ?? string.Empty);
            current = parent;
        }
        return names;
    }

    private static string StepBone(List<string> choices, string current, int dir)
    {
        if (choices.Count == 0) return current;
        int i = choices.FindIndex(b => string.Equals(b, current, StringComparison.Ordinal));
        return choices[((i < 0 ? 0 : i + dir) % choices.Count + choices.Count) % choices.Count];
    }

    /// <summary>Re-resolves chain <paramref name="index"/> on the rest pose and makes it the solved one again.</summary>
    private void RefreshChain(int index)
    {
        if (_rigReady)
        {
            var frame = PoseAuthoring.GetRigFrame(_view.Preview);
            while (_chainInfo.Count < _chains.Count) _chainInfo.Add(new ChainInfo());
            _chainInfo[index] = ResolveRest(_chains[index], frame);
        }
        int joint = _joint;
        int prop = _propIndex;
        SelectChain(index);
        _joint = Math.Clamp(joint, 0, Math.Max(0, JointCount - 1));
        RebuildProps();
        _propIndex = Math.Clamp(prop, 0, Math.Max(0, _props.Count - 1));
        _dirty = true;
    }

    /// <summary>
    /// Adds a chain ending at the selected joint's bone (else the current chain's effector), climbing two parents: a
    /// shoulder-elbow-wrist style limb, solved by the two-bone solver. Its tuning starts from the selected chain's.
    /// </summary>
    public void AddChain(string? effector = null)
    {
        string bone = effector ?? (JointName(_joint).Length > 0 ? JointName(_joint) : _chain < _chains.Count ? _chains[_chain].EndEffectorBone : BoneNames().LastOrDefault() ?? string.Empty);
        var spec = new FabrikChainSpec { EndEffectorBone = bone, MaxChainLength = 2, Iterations = 10, Tolerance = 1e-3f };
        if (_chain >= 0 && _chain < _chains.Count)
        {
            FabrikChainSpec.CopyTuning(_chains[_chain], ref spec);
            spec.TargetIsSocket = false;
            spec.EffectorSocketPosition = Vector3.Zero;
            spec.EffectorSocketRotation = default;
        }
        _chains.Add(spec);
        _chainOrigins.Add(null);
        _chainInfo.Add(new ChainInfo());
        RefreshChain(_chains.Count - 1);
        SetStatus($"Added chain {_chains.Count}: {(string.IsNullOrEmpty(bone) ? "pick an effector bone" : $"two parents up from '{bone}'")}. Save to keep it.");
    }

    /// <summary>Removes the selected chain.</summary>
    public void RemoveChain()
    {
        if (_chain < 0 || _chain >= _chains.Count) return;
        var removed = _chains[_chain];
        _chains.RemoveAt(_chain);
        if (_chain < _chainOrigins.Count) _chainOrigins.RemoveAt(_chain);
        if (_chain < _chainInfo.Count) _chainInfo.RemoveAt(_chain);
        _dirty = true;
        if (_chains.Count == 0)
        {
            var preview = _view.Preview;
            if (SkeletonHierarchy.IsAlive(preview) && preview.Has<FabrikChainSourceComponent>())
                preview.Get<FabrikChainSourceComponent>().Chains = new List<FabrikChainSpec>();
            _chain = 0;
            RebuildProps();
        }
        else SelectChain(Math.Min(_chain, _chains.Count - 1));
        SetStatus($"Removed the chain to '{removed.EndEffectorBone}'. Save to keep the change.");
    }

    private float AngleStep => _coarse ? 15f : 5f;

    private delegate void RangeSetter(ref IKBoneConstraint c, float degrees);

    private void AddRangeProp(string bone, string label, Func<IKBoneConstraint, float> get, RangeSetter set, float lo, float hi)
    {
        _props.Add(new Prop(label, () => Deg(get(GetConstraint(bone))),
            d => EditJoint(x => { set(ref x, Math.Clamp(get(x) + d * AngleStep, lo, hi)); return x; }),
            v => EditJoint(x => { set(ref x, Math.Clamp(v, lo, hi)); return x; })));
    }

    /// <summary>
    /// Starting ranges when a joint is switched to an anatomical type (degrees, from rest): a pivot only twists, a saddle and
    /// a condyloid swing both ways without twisting, a plane joint glides a little every way, a ball and socket swings wide
    /// and twists.
    /// </summary>
    public static void ApplyAnatomicalDefaults(ref IKBoneConstraint x)
    {
        (float sx, float sz, float tw) = x.Type switch
        {
            IKConstraintType.Pivot => (0f, 0f, 80f),
            IKConstraintType.Saddle => (30f, 20f, 5f),
            IKConstraintType.Condyloid => (60f, 25f, 0f),
            IKConstraintType.Plane => (10f, 10f, 5f),
            _ => (90f, 90f, 60f) // ball and socket
        };
        x.SwingXMinDegrees = -sx; x.SwingXMaxDegrees = sx;
        x.SwingZMinDegrees = -sz; x.SwingZMaxDegrees = sz;
        x.TwistMinDegrees = -tw; x.TwistMaxDegrees = tw;
    }

    private static readonly Vector3[] AxisChoices = { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };

    private static Vector3 NextAxis(Vector3 axis, int dir)
    {
        int i = axis.LengthSquared() > 1e-8f ? Array.FindIndex(AxisChoices, a => Vector3.DistanceSquared(a, Vector3.Normalize(axis)) < 1e-4f) : -1;
        return AxisChoices[((i < 0 ? 0 : i) + dir + AxisChoices.Length) % AxisChoices.Length];
    }

    private static string FormatAxis(Vector3 a) =>
        MathF.Abs(a.X) > 0.99f ? (a.X > 0 ? "+X" : "-X") : MathF.Abs(a.Y) > 0.99f ? (a.Y > 0 ? "+Y" : "-Y") : MathF.Abs(a.Z) > 0.99f ? (a.Z > 0 ? "+Z" : "-Z") : $"[{a.X:0.00} {a.Y:0.00} {a.Z:0.00}]";

    private static string Deg(float v) => $"{v:0.#} deg";

    private void RebuildProps()
    {
        _props.Clear();
        string bone = JointName(_joint);
        if (bone.Length > 0)
        {
            var c = GetConstraint(bone);
            _props.Add(new Prop("Limit", () => GetConstraint(bone).Type.ToString(), d => EditJoint(x =>
            {
                var types = Enum.GetValues<IKConstraintType>();
                x.Type = types[(Array.IndexOf(types, x.Type) + d + types.Length) % types.Length];
                if (x.Type == IKConstraintType.Hinge && x.MaxHingeAngleDegrees == 0f && x.MinAngleDegrees == 0f) x.MaxHingeAngleDegrees = 120f;
                if (x.Type == IKConstraintType.Hinge && x.HingeAxis.LengthSquared() < 1e-8f) x.HingeAxis = Vector3.UnitX;
                if (x.Type == IKConstraintType.Cone && x.MaxAngleDegrees <= 0f) x.MaxAngleDegrees = 45f;
                if (FabrikJointLimit.IsAnatomical(x.Type)) ApplyAnatomicalDefaults(ref x);
                return x;
            })));
            if (c.Type == IKConstraintType.Cone)
            {
                _props.Add(new Prop("Cone max", () => Deg(GetConstraint(bone).MaxAngleDegrees),
                    d => EditJoint(x => { x.MaxAngleDegrees = Math.Clamp(x.MaxAngleDegrees + d * AngleStep, 0f, 180f); return x; }),
                    v => EditJoint(x => { x.MaxAngleDegrees = Math.Clamp(v, 0f, 180f); return x; })));
            }
            else if (c.Type == IKConstraintType.Hinge)
            {
                _props.Add(new Prop("Hinge axis", () => FormatAxis(GetConstraint(bone).HingeAxis) + " (bone)", d => EditJoint(x => { x.HingeAxis = NextAxis(x.HingeAxis, d); return x; })));
                _props.Add(new Prop("Min angle", () => Deg(GetConstraint(bone).MinAngleDegrees),
                    d => EditJoint(x => { x.MinAngleDegrees = Math.Clamp(x.MinAngleDegrees + d * AngleStep, -180f, x.MaxHingeAngleDegrees); return x; }),
                    v => EditJoint(x => { x.MinAngleDegrees = Math.Clamp(v, -180f, x.MaxHingeAngleDegrees); return x; })));
                _props.Add(new Prop("Max angle", () => Deg(GetConstraint(bone).MaxHingeAngleDegrees),
                    d => EditJoint(x => { x.MaxHingeAngleDegrees = Math.Clamp(x.MaxHingeAngleDegrees + d * AngleStep, x.MinAngleDegrees, 180f); return x; }),
                    v => EditJoint(x => { x.MaxHingeAngleDegrees = Math.Clamp(v, x.MinAngleDegrees, 180f); return x; })));
                _props.Add(new Prop("Allow twist", () => GetConstraint(bone).AllowTwist ? "on (plane turns)" : "off (fixed plane)",
                    d => EditJoint(x => { x.AllowTwist = !x.AllowTwist; return x; })));
            }
            else if (FabrikJointLimit.IsAnatomical(c.Type))
            {
                // Ranges from the rest pose, in the bone's own axes (+Y along the bone).
                AddRangeProp(bone, "Swing X min", x => x.SwingXMinDegrees, (ref IKBoneConstraint x, float v) => x.SwingXMinDegrees = v, -180f, 0f);
                AddRangeProp(bone, "Swing X max", x => x.SwingXMaxDegrees, (ref IKBoneConstraint x, float v) => x.SwingXMaxDegrees = v, 0f, 180f);
                AddRangeProp(bone, "Swing Z min", x => x.SwingZMinDegrees, (ref IKBoneConstraint x, float v) => x.SwingZMinDegrees = v, -180f, 0f);
                AddRangeProp(bone, "Swing Z max", x => x.SwingZMaxDegrees, (ref IKBoneConstraint x, float v) => x.SwingZMaxDegrees = v, 0f, 180f);
                AddRangeProp(bone, "Twist min", x => x.TwistMinDegrees, (ref IKBoneConstraint x, float v) => x.TwistMinDegrees = v, -180f, 0f);
                AddRangeProp(bone, "Twist max", x => x.TwistMaxDegrees, (ref IKBoneConstraint x, float v) => x.TwistMaxDegrees = v, 0f, 180f);
            }
        }

        _props.Add(new Prop("Target rotation", () => _useRotation ? "on (location + rotation)" : "off (location only)",
            _ => { _useRotation = !_useRotation; _uiDirty = true; }));

        if (_chain >= 0 && _chain < _chains.Count)
        {
            _props.Add(new Prop("Effector bone", () => Or(_chains[_chain].EndEffectorBone, "(none)"),
                d => EditChainBones(s => { s.EndEffectorBone = StepBone(BoneNames(), s.EndEffectorBone, d); return KeepSourceAbove(s); }),
                SetText: t => TrySetBone(t, BoneNames(), (ref FabrikChainSpec s, string b) => { s.EndEffectorBone = b; s = KeepSourceAbove(s); })));
            _props.Add(new Prop("Source bone", () => Or(_chains[_chain].SourceBone, "(by hops)"),
                d => EditChainBones(s => { s.SourceBone = StepBone(SourceChoices(s.EndEffectorBone), s.SourceBone ?? string.Empty, d); return s; }),
                SetText: t => TrySetBone(t, SourceChoices(_chains[_chain].EndEffectorBone), (ref FabrikChainSpec s, string b) => s.SourceBone = b)));
            _props.Add(new Prop("Hold source", () => _chains[_chain].HoldSource ? "yes (only the bones below it turn)" : "no (it turns too)",
                _ => EditChainBones(s => { s.HoldSource = !s.HoldSource; return s; })));
            _props.Add(new Prop("Max hops", () => !string.IsNullOrEmpty(_chains[_chain].SourceBone) ? "(up to the source bone)" : _chains[_chain].MaxChainLength > 0 ? $"{_chains[_chain].MaxChainLength}" : "auto (16)",
                d => EditChainBones(s => { s.MaxChainLength = Math.Clamp(s.MaxChainLength + d, 0, 16); return s; }),
                v => EditChainBones(s => { s.MaxChainLength = Math.Clamp((int)MathF.Round(v), 0, 16); return s; })));
            _props.Add(new Prop("Iterations", () => $"{(_chains[_chain].Iterations > 0 ? _chains[_chain].Iterations : 10)}",
                d => EditChain(s => { s.Iterations = Math.Clamp((s.Iterations > 0 ? s.Iterations : 10) + d * (_coarse ? 4 : 1), 1, 64); return s; }),
                v => EditChain(s => { s.Iterations = Math.Clamp((int)MathF.Round(v), 1, 64); return s; })));
            _props.Add(new Prop("Tolerance", () => $"{(_chains[_chain].Tolerance > 0f ? _chains[_chain].Tolerance : 1e-3f) * 1000f:0.###} mm",
                d => EditChain(s => { s.Tolerance = Math.Clamp((s.Tolerance > 0f ? s.Tolerance : 1e-3f) * (d > 0 ? 2f : 0.5f), 1e-5f, 0.05f); return s; }),
                v => EditChain(s => { s.Tolerance = Math.Clamp(v, 1e-5f, 0.05f); return s; })));

            // Two-bone solver tuning (limbs): see FabrikChainSpec.
            _props.Add(new Prop("Solver", () => _chains[_chain].Solver.ToString(),
                d => EditChain(s => { var k = Enum.GetValues<IKSolverKind>(); s.Solver = k[(Array.IndexOf(k, s.Solver) + d + k.Length) % k.Length]; return s; })));
            _props.Add(new Prop("Soft reach", () => $"{_chains[_chain].SoftReach * 1000f:0} mm",
                d => EditChain(s => { s.SoftReach = Math.Clamp(s.SoftReach + d * (_coarse ? 0.02f : 0.005f), 0f, 0.2f); return s; }),
                v => EditChain(s => { s.SoftReach = Math.Clamp(v, 0f, 0.2f); return s; })));
            _props.Add(new Prop("Avoid body", () => _chains[_chain].AvoidBody ? "yes" : "no",
                _ => EditChain(s => { s.AvoidBody = !s.AvoidBody; return s; })));
            _props.Add(new Prop("Distribute bend", () => _chains[_chain].DistributeBend ? "yes (every joint shares the turn)" : "no",
                _ => EditChain(s => { s.DistributeBend = !s.DistributeBend; return s; })));
            _props.Add(new Prop("Limb radius", () => $"{_chains[_chain].LimbRadius * 1000f:0} mm",
                d => EditChain(s => { s.LimbRadius = Math.Clamp(s.LimbRadius + d * (_coarse ? 0.02f : 0.005f), 0f, 0.2f); return s; }),
                v => EditChain(s => { s.LimbRadius = Math.Clamp(v, 0f, 0.2f); return s; })));
            _props.Add(new Prop("Wrist cone", () => Deg(_chains[_chain].EffectorConeDegrees),
                d => EditChain(s => { s.EffectorConeDegrees = Math.Clamp(s.EffectorConeDegrees + d * AngleStep, 0f, 180f); return s; }),
                v => EditChain(s => { s.EffectorConeDegrees = Math.Clamp(v, 0f, 180f); return s; })));
        }
        _propIndex = Math.Clamp(_propIndex, 0, Math.Max(0, _props.Count - 1));
        _uiDirty = true;
    }

    // =====================================================================================================
    // Live preview: target and chain
    // =====================================================================================================

    private Vector3D<double> CameraPosition => SkeletonHierarchy.IsAlive(_view.Camera) ? _view.Camera.Get<TransformComponent>().Position : _view.Origin;

    private static float Wrap(float t) => t - MathF.Floor(t);
    private static float Triangle(float t) => 1f - MathF.Abs(2f * Wrap(t) - 1f);

    private void UpdateTarget(float dt)
    {
        if (_chain >= _chainInfo.Count || _chainInfo[_chain].Rest.Count < 2) return;
        var frame = PoseAuthoring.GetRigFrame(_view.Preview);

        if (_mode == TargetMode.Free)
        {
            var pos = frame.ToWorld(_target);
            var rot = Quaternion.Concatenate(_targetRot, frame.Rotation);
            if (Gizmo.Update(ref pos, ref rot, CameraPosition, !Input.IsMouseCapturedByUi))
            {
                _target = frame.ToLocal(pos);
                _targetRot = Quaternion.Normalize(Quaternion.Concatenate(rot, Quaternion.Inverse(frame.Rotation)));
            }
            return;
        }

        if (!_paused) _sweepT = Wrap(_sweepT + dt / SweepPeriod);
        _target = SweepPoint(_sweepT);
    }

    /// <summary>The target of the current sweep at phase <paramref name="t"/> (0..1), in the rig frame.</summary>
    private Vector3 SweepPoint(float t)
    {
        var info = _chainInfo[_chain];
        Vector3 root = info.Rest[0], effector = info.Rest[^1];
        Vector3 toEffector = FabrikSolver.TryNormalize(effector - root, out var d) ? d : -Vector3.UnitY;

        switch (_mode)
        {
            case TargetMode.Reach:
                return root + toEffector * (info.Length * (0.25f + 0.95f * Triangle(t)));

            case TargetMode.Orbit:
            {
                Vector3 normal = BendPlaneNormal(BendJoint());
                Vector3 u = toEffector - normal * Vector3.Dot(toEffector, normal);
                if (!FabrikSolver.TryNormalize(u, out u)) u = FabrikSolver.AnyPerpendicular(normal);
                Vector3 v = Vector3.Cross(normal, u);
                float a = MathF.Tau * t;
                return root + (MathF.Cos(a) * u + MathF.Sin(a) * v) * (info.Length * 0.75f);
            }

            default: // Bend
            {
                int j = BendJoint();
                Vector3 joint = info.Rest[j];
                Vector3 parentDir = FabrikSolver.TryNormalize(joint - info.Rest[j - 1], out var pd) ? pd : toEffector;
                Vector3 axis = BendPlaneNormal(j);
                Vector3 refDir = parentDir - axis * Vector3.Dot(parentDir, axis);
                if (!FabrikSolver.TryNormalize(refDir, out refDir)) refDir = FabrikSolver.AnyPerpendicular(axis);
                float below = 0f;
                for (int i = j; i < info.Rest.Count - 1; i++) below += Vector3.Distance(info.Rest[i], info.Rest[i + 1]);
                BendRange(j, out float lo, out float hi);
                float angle = (lo + (hi - lo) * Triangle(t)) * MathF.PI / 180f;
                return joint + Vector3.Transform(refDir, Quaternion.CreateFromAxisAngle(axis, angle)) * below;
            }
        }
    }

    /// <summary>The joint the bend sweep turns about: the selected one when it is in the middle of the chain.</summary>
    private int BendJoint()
    {
        int n = JointCount;
        if (n < 3) return Math.Max(0, n - 1);
        return Math.Clamp(_joint, 1, n - 2);
    }

    /// <summary>Bend sweep range (degrees): the joint's limits plus an overshoot each side, so the clamp shows.</summary>
    private void BendRange(int j, out float lo, out float hi)
    {
        var c = GetConstraint(JointName(j));
        switch (c.Type)
        {
            case IKConstraintType.Hinge:
                float max = c.MaxHingeAngleDegrees != 0f ? c.MaxHingeAngleDegrees : c.MaxAngleDegrees;
                lo = MathF.Min(c.MinAngleDegrees, max) - BendOvershootDegrees;
                hi = MathF.Max(c.MinAngleDegrees, max) + BendOvershootDegrees;
                break;
            case IKConstraintType.Cone:
                lo = -(c.MaxAngleDegrees + BendOvershootDegrees);
                hi = c.MaxAngleDegrees + BendOvershootDegrees;
                break;
            case var t when FabrikJointLimit.IsAnatomical(t):
                lo = c.SwingXMinDegrees - BendOvershootDegrees;
                hi = c.SwingXMaxDegrees + BendOvershootDegrees;
                break;
            default:
                lo = -150f;
                hi = 150f;
                break;
        }
    }

    private string BendRangeText()
    {
        BendRange(BendJoint(), out float lo, out float hi);
        return $"{lo:0} to {hi:0} deg";
    }

    /// <summary>
    /// The plane joint <paramref name="j"/> bends in, as its normal in the rig frame: the hinge axis the solver uses
    /// (from its last record), else the rest pose's bend plane.
    /// </summary>
    private Vector3 BendPlaneNormal(int j)
    {
        var frame = PoseAuthoring.GetRigFrame(_view.Preview);
        var record = Record;
        var c = GetConstraint(JointName(j));
        if (c.Type == IKConstraintType.Hinge && record != null && j < record.Count && record.Limits[j].Type == IKConstraintType.Hinge)
            return Vector3.Normalize(Vector3.Transform(record.Limits[j].HingeAxis, Quaternion.Inverse(frame.Rotation)));

        var info = _chainInfo[_chain];
        if (j > 0 && j < info.Rest.Count - 1)
        {
            Vector3 n = Vector3.Cross(info.Rest[j] - info.Rest[j - 1], info.Rest[j + 1] - info.Rest[j]);
            if (FabrikSolver.TryNormalize(n, out n)) return n;
        }
        return Vector3.UnitX;
    }

    /// <summary>Writes the working chain (target, tuning, iterations, tolerance) into the preview's solved chain.</summary>
    private void WriteChain()
    {
        var preview = _view.Preview;
        if (!preview.Has<FabrikChainSourceComponent>() || _chain >= _chains.Count) return;
        ref var source = ref preview.Get<FabrikChainSourceComponent>();
        if (source.Chains == null || source.Chains.Count == 0) return;
        if (!ReferenceEquals(source.Constraints, _constraints)) source.Constraints = _constraints;

        var spec = source.Chains[0];
        var working = _chains[_chain];
        FabrikChainSpec.CopyTuning(working, ref spec);
        spec.Iterations = working.Iterations;
        spec.Tolerance = working.Tolerance;
        var targetFrame = PoseAuthoring.GetRigFrame(preview);
        spec.TargetPosition = targetFrame.ToWorld(_target);
        // Full transform: the end bone takes the target's rotation (so its own limit can be tried out), or position only.
        spec.HasTargetRotation = _useRotation;
        spec.TargetIsSocket = false;
        spec.TargetRotation = Quaternion.Normalize(Quaternion.Concatenate(_targetRot, targetFrame.Rotation));
        spec.Claimed = true; // the preview solves the selected chain, a pose-only one too
        source.Chains[0] = spec;
    }

    // =====================================================================================================
    // Measuring (same angles the solver clamps)
    // =====================================================================================================

    /// <summary>Joint <paramref name="j"/>'s angle in the solver's terms for its limit, from the record's solved pose.</summary>
    /// <summary>
    /// The two directions a joint's limit compares: for a middle joint the links either side; for the source bone where
    /// its link started and where it went; for the end bone the last link and the end bone's own solved axis.
    /// </summary>
    public static bool LinkDirections(FABRIKSolverSystem.ChainSolveRecord r, int j, out Vector3 parentDir, out Vector3 childDir)
    {
        parentDir = childDir = Vector3.Zero;
        if (j < 0 || j >= r.Count || r.Count < 2) return false;
        if (j == 0)
        {
            Vector3 start = r.RootReference.LengthSquared() > 1e-10f ? r.RootReference : r.Start[1] - r.Start[0];
            return FabrikSolver.TryNormalize(start, out parentDir) && FabrikSolver.TryNormalize(r.Solved[1] - r.Solved[0], out childDir);
        }
        if (j == r.Count - 1)
            return FabrikSolver.TryNormalize(r.Solved[j] - r.Solved[j - 1], out parentDir) && FabrikSolver.TryNormalize(r.EndDirection, out childDir);
        return FabrikSolver.TryNormalize(r.Solved[j] - r.Solved[j - 1], out parentDir) && FabrikSolver.TryNormalize(r.Solved[j + 1] - r.Solved[j], out childDir);
    }

    public static bool TryMeasure(FABRIKSolverSystem.ChainSolveRecord r, int j, out float degrees, out bool atLimit)
    {
        degrees = 0f;
        atLimit = false;
        if (!LinkDirections(r, j, out var parentDir, out var childDir)) return false;

        var limit = r.Limits[j];
        const float tol = 0.5f;
        const float toDeg = 180f / MathF.PI;
        switch (limit.Type)
        {
            case IKConstraintType.Hinge when !limit.AllowTwist:
            {
                Vector3 axis = limit.HingeAxis;
                if (!FabrikSolver.TryNormalize(parentDir - axis * Vector3.Dot(parentDir, axis), out var refDir) ||
                    !FabrikSolver.TryNormalize(childDir - axis * Vector3.Dot(childDir, axis), out var childProj)) return false;
                degrees = MathF.Atan2(Vector3.Dot(Vector3.Cross(refDir, childProj), axis), Math.Clamp(Vector3.Dot(refDir, childProj), -1f, 1f)) * toDeg;
                atLimit = MathF.Abs(degrees - limit.MinHingeRadians * toDeg) < tol || MathF.Abs(degrees - limit.MaxHingeRadians * toDeg) < tol;
                return true;
            }
            case IKConstraintType.Hinge:
                degrees = MathF.Acos(Math.Clamp(Vector3.Dot(parentDir, childDir), -1f, 1f)) * toDeg;
                atLimit = MathF.Abs(degrees - MathF.Max(0f, limit.MinHingeRadians) * toDeg) < tol || MathF.Abs(degrees - limit.MaxHingeRadians * toDeg) < tol;
                return true;
            case IKConstraintType.Cone:
                degrees = MathF.Acos(Math.Clamp(Vector3.Dot(parentDir, childDir), -1f, 1f)) * toDeg;
                atLimit = degrees > limit.MaxConeRadians * toDeg - tol;
                return true;
            case var t when FabrikJointLimit.IsAnatomical(t):
            {
                // Swing from the rest direction; at the limit when a degree further out along the same heading gets clamped.
                Quaternion frame = limit.FrameFor(j == 0 ? Vector3.Zero : parentDir);
                Vector3 rest = Vector3.Transform(Vector3.UnitY, frame);
                degrees = MathF.Acos(Math.Clamp(Vector3.Dot(rest, childDir), -1f, 1f)) * toDeg;
                Vector3 side = Vector3.Cross(rest, childDir);
                if (!FabrikSolver.TryNormalize(side, out side)) side = FabrikSolver.AnyPerpendicular(rest);
                Vector3 further = Vector3.Transform(childDir, Quaternion.CreateFromAxisAngle(side, 1f / toDeg));
                Vector3 kept = FabrikSolver.ConstrainSwing(frame, further, limit);
                atLimit = Vector3.Dot(kept, further) < MathF.Cos(tol / toDeg);
                return true;
            }
            default:
                degrees = MathF.Acos(Math.Clamp(Vector3.Dot(parentDir, childDir), -1f, 1f)) * toDeg;
                return true;
        }
    }

    // =====================================================================================================
    // Overlay
    // =====================================================================================================

    private void DrawOverlay()
    {
        if (!_overlay.IsAlive()) return;
        _view.BeginDots(_overlay);
        var pen = _view.Pen;
        if (!_rigReady || !SkeletonHierarchy.IsAlive(_view.Preview)) { _view.EndDots(); return; }

        // Whole skeleton, dim.
        foreach (var bone in _allBones)
        {
            if (!SkeletonHierarchy.IsAlive(bone) || !SkeletonHierarchy.TryGetParent(bone, out var parent) || !parent.Has<BoneComponent>()) continue;
            pen.Line(parent.Get<TransformComponent>().WorldMatrix.GetTranslation(), bone.Get<TransformComponent>().WorldMatrix.GetTranslation(), BoneColor, 1.2f);
        }

        var frame = PoseAuthoring.GetRigFrame(_view.Preview);
        var targetWorld = frame.ToWorld(_target);
        var record = Record;
        bool fresh = record != null && record.Count >= 2 && _solver.SolveCount - record.Frame <= 2;

        if (fresh)
        {
            var r = record!;
            _view.Basis(out _, out var right, out var up);
            pen.Circle(r.World(0), right, up, r.TotalLength, ReachColor, 64, 1.2f);

            for (int i = 0; i < r.Count - 1; i++)
                pen.Line(r.World(i), r.World(i + 1), ChainColor, 3f);

            for (int j = 0; j < r.Count; j++) DrawLimit(r, j, j == _joint);
            if (r.EndDirection.LengthSquared() > 1e-8f)
                pen.Line(r.World(r.Count - 1), r.World(r.Count - 1) + (Vector3.Normalize(r.EndDirection) * 0.12f).ToDouble(), ChainColor, 2.4f);

            if (r.Count == 3 && r.BendNormal.LengthSquared() > 1e-8f)
                pen.Arrow(r.World(1), r.World(1) + (Vector3.Normalize(r.BendNormal) * 0.18f).ToDouble(), BendAxisColor, 2f, 0.04f);

            for (int i = 0; i < r.Count; i++)
            {
                var type = r.Limits[i].Type;
                var color = i == _joint ? SelectedColor : type == IKConstraintType.Hinge ? JointHingeColor : type == IKConstraintType.Cone || FabrikJointLimit.IsAnatomical(type) ? JointConeColor : JointNoneColor;
                pen.Point(r.World(i), color, i == _joint ? 11f : 7f);
            }

            float miss = (float)(r.World(r.Count - 1) - targetWorld).Length;
            pen.Line(r.World(r.Count - 1), targetWorld, miss < 0.01f ? ReachedColor : MissColor, 1.5f);
        }

        if (_mode != TargetMode.Free)
        {
            Span<Vector3D<double>> path = stackalloc Vector3D<double>[49];
            for (int i = 0; i < path.Length; i++) path[i] = frame.ToWorld(SweepPoint(i / (float)(path.Length - 1)));
            pen.Polyline(path, SweepPathColor, 1.5f);
            pen.Point(targetWorld, TargetColor, 10f);
        }
        else
        {
            Gizmo.Draw(pen, targetWorld, Quaternion.Concatenate(_targetRot, frame.Rotation), CameraPosition);
        }

        _view.EndDots();
    }

    /// <summary>The limit at joint <paramref name="j"/>: allowed hinge arc and axis, or cone rim, plus the reference and current child direction.</summary>
    private void DrawLimit(FABRIKSolverSystem.ChainSolveRecord r, int j, bool selected)
    {
        var limit = r.Limits[j];
        var pen = _view.Pen;
        var joint = r.World(j);
        if (limit.Type == IKConstraintType.None || !LinkDirections(r, j, out var parentDir, out var childDir)) return;

        float childLen = j < r.Count - 1 ? Vector3.Distance(r.Solved[j], r.Solved[j + 1]) : 0.15f;
        float radius = Math.Clamp(childLen * 0.55f, 0.06f, 0.22f) * (selected ? 1.15f : 0.9f);
        float width = selected ? 2.6f : 1.6f;
        TryMeasure(r, j, out _, out bool atLimit);
        Vector4 child = atLimit ? ChildLimitColor : ChildFreeColor;

        switch (limit.Type)
        {
            case IKConstraintType.Hinge when !limit.AllowTwist:
            {
                Vector3 axis = limit.HingeAxis;
                if (!FabrikSolver.TryNormalize(parentDir - axis * Vector3.Dot(parentDir, axis), out var refDir)) return;
                Vector3 v = Vector3.Cross(axis, refDir);
                pen.Line(joint - (axis * radius * 0.7f).ToDouble(), joint + (axis * radius * 0.7f).ToDouble(), JointHingeColor, width);
                pen.Line(joint, joint + (refDir * radius).ToDouble(), ReferenceColor, 1.2f);
                float lo = limit.MinHingeRadians, hi = limit.MaxHingeRadians;
                pen.Circle(joint, refDir, v, radius, RangeColor, Math.Max(6, (int)((hi - lo) / 0.12f)), width, lo, hi - lo);
                pen.Line(joint, joint + ((MathF.Cos(lo) * refDir + MathF.Sin(lo) * v) * radius).ToDouble(), RangeColor, 1.2f);
                pen.Line(joint, joint + ((MathF.Cos(hi) * refDir + MathF.Sin(hi) * v) * radius).ToDouble(), RangeColor, 1.2f);
                Vector3 childProj = childDir - axis * Vector3.Dot(childDir, axis);
                if (FabrikSolver.TryNormalize(childProj, out childProj))
                    pen.Line(joint, joint + (childProj * radius * 1.15f).ToDouble(), child, width);
                break;
            }
            case IKConstraintType.Hinge:
            {
                // Twisting hinge: the plane follows the limb, only bend amount and side are limited.
                Vector3 axis = limit.HingeAxis;
                Vector3 normal = Vector3.Cross(parentDir, childDir);
                if (!FabrikSolver.TryNormalize(normal, out normal) && !FabrikSolver.TryNormalize(axis - parentDir * Vector3.Dot(axis, parentDir), out normal)) return;
                if (Vector3.Dot(normal, axis) < 0f) normal = -normal;
                Vector3 v = Vector3.Cross(normal, parentDir);
                float lo = MathF.Max(0f, limit.MinHingeRadians), hi = MathF.Max(0f, limit.MaxHingeRadians);
                pen.Line(joint - (axis * radius * 0.5f).ToDouble(), joint + (axis * radius * 0.5f).ToDouble(), JointHingeColor with { W = 0.5f }, 1.2f);
                pen.Line(joint, joint + (parentDir * radius).ToDouble(), ReferenceColor, 1.2f);
                pen.Circle(joint, parentDir, v, radius, RangeColor, Math.Max(6, (int)((hi - lo) / 0.12f)), width, lo, hi - lo);
                pen.Line(joint, joint + (childDir * radius * 1.15f).ToDouble(), child, width);
                break;
            }
            case IKConstraintType.Cone:
            {
                float a = limit.MaxConeRadians;
                Vector3 u = FabrikSolver.AnyPerpendicular(parentDir);
                Vector3 v = Vector3.Cross(parentDir, u);
                pen.Line(joint, joint + (parentDir * radius).ToDouble(), ReferenceColor, 1.2f);
                pen.Circle(joint + (parentDir * (radius * MathF.Cos(a))).ToDouble(), u, v, radius * MathF.Sin(a), RangeColor, 32, width);
                for (int k = 0; k < 4; k++)
                {
                    Vector3 side = k switch { 0 => u, 1 => v, 2 => -u, _ => -v };
                    pen.Line(joint, joint + ((parentDir * MathF.Cos(a) + side * MathF.Sin(a)) * radius).ToDouble(), RangeColor with { W = 0.5f }, 1f);
                }
                pen.Line(joint, joint + (childDir * radius * 1.15f).ToDouble(), child, width);
                break;
            }
            case var t when FabrikJointLimit.IsAnatomical(t):
            {
                // Rest direction, the bone's X (swing-X axis), and the reachable rim traced by clamping a direction
                // pointing almost straight back at every heading round the rest axis.
                Quaternion frame = limit.FrameFor(j == 0 ? Vector3.Zero : parentDir);
                Vector3 fx = Vector3.Transform(Vector3.UnitX, frame), fy = Vector3.Transform(Vector3.UnitY, frame), fz = Vector3.Transform(Vector3.UnitZ, frame);
                pen.Line(joint, joint + (fy * radius).ToDouble(), ReferenceColor, 1.2f);
                pen.Line(joint - (fx * radius * 0.5f).ToDouble(), joint + (fx * radius * 0.5f).ToDouble(), JointHingeColor with { W = 0.5f }, 1.2f);
                Span<Vector3D<double>> rim = stackalloc Vector3D<double>[49];
                for (int k = 0; k < rim.Length; k++)
                {
                    float phi = k / (float)(rim.Length - 1) * MathF.Tau;
                    Vector3 probe = Vector3.Normalize(-fy + (fx * MathF.Cos(phi) + fz * MathF.Sin(phi)) * 0.02f);
                    rim[k] = joint + (FabrikSolver.ConstrainSwing(frame, probe, limit) * radius).ToDouble();
                    if (k % 12 == 0) pen.Line(joint, rim[k], RangeColor with { W = 0.5f }, 1f);
                }
                pen.Polyline(rim, RangeColor, width);
                pen.Line(joint, joint + (childDir * radius * 1.15f).ToDouble(), child, width);
                break;
            }
        }
    }

    // =====================================================================================================
    // Panel
    // =====================================================================================================

    private void RefreshUi()
    {
        _uiDirty = false;
        SetText(_status, _statusText);
        SetText(_protoLabel, _view.PreviewPrototype.Length > 0 ? _view.PreviewPrototype + (_dirty ? " *" : "") : "(none)");

        if (_chain < _chains.Count)
        {
            var spec = _chains[_chain];
            SetText(_chainLabel, $"{_chain + 1}/{_chains.Count}  {(string.IsNullOrEmpty(spec.SourceBone) ? "?" : spec.SourceBone)} > {spec.EndEffectorBone}");
        }
        else SetText(_chainLabel, "(no chains)");

        int n = JointCount;
        string bone = JointName(_joint);
        var c = GetConstraint(bone);
        string role = _joint == 0 ? "source" : _joint == n - 1 ? "end" : "joint";
        string link = _joint == 0 ? "against where it starts" : $"{JointName(_joint - 1)} -> {bone}";
        SetText(_jointLabel, bone.Length > 0 ? $"{_joint + 1}/{n} {bone} ({role}: {link})" : "(no skeleton yet)");
        SetText(_stepButton, _coarse ? "coarse" : "fine");
        SetText(_modeLabel, _mode switch { TargetMode.Free => "Free (gizmo)", TargetMode.Orbit => "Orbit sweep", TargetMode.Reach => "Reach sweep", _ => "Bend sweep" });
        SetText(_pauseButton, _paused ? "Play" : "Pause");
        SetText(_scrubLabel, _mode == TargetMode.Free ? "-" : $"{_sweepT * 100f:0}%");
        SetText(_readout, BuildReadout(bone, c, role));
    }

    private string BuildReadout(string bone, IKBoneConstraint c, string role)
    {
        var r = Record;
        if (!_rigReady || r == null || r.Count < 2) return "Waiting for the first solve...";
        var lines = new List<string>();

        if (bone.Length > 0 && _boneLookup.TryGetValue(bone, out var boneEntity) && boneEntity.Has<IKJointConstraintComponent>())
            lines.Add("This bone has its own IKJointConstraint component, which wins over the list edited here.");

        if (role == "source") lines.Add(FabrikJointLimit.IsAnatomical(c.Type) ? "source: limited against its rest direction under the bone above."
            : "source: limited against the direction it starts in (the animated pose).");
        if (role == "end") lines.Add(_useRotation ? "end: its own axis (from the target's rotation) is limited against the last link."
            : "end: turn 'Target rotation' on to aim the end bone; without it the end keeps its pose.");
        if (TryMeasure(r, _joint, out float deg, out bool atLimit))
        {
            lines.Add(c.Type switch
            {
                IKConstraintType.Hinge when !c.AllowTwist => $"hinge angle {deg:0.0} deg in [{c.MinAngleDegrees:0}, {c.MaxHingeAngleDegrees:0}]",
                IKConstraintType.Hinge => $"bend {deg:0.0} deg in [{MathF.Max(0f, c.MinAngleDegrees):0}, {c.MaxHingeAngleDegrees:0}] (twisting)",
                IKConstraintType.Cone => $"deflection {deg:0.0} deg of max {c.MaxAngleDegrees:0}",
                var t when FabrikJointLimit.IsAnatomical(t) =>
                    $"{t}: swing {deg:0.0} deg from rest (X [{c.SwingXMinDegrees:0}, {c.SwingXMaxDegrees:0}], Z [{c.SwingZMinDegrees:0}, {c.SwingZMaxDegrees:0}], twist [{c.TwistMinDegrees:0}, {c.TwistMaxDegrees:0}])",
                _ => $"no limit; bend {deg:0.0} deg"
            } + (atLimit ? "  AT LIMIT" : ""));
        }

        float miss = Vector3.Distance(r.Solved[r.Count - 1], r.Target);
        lines.Add($"{r.Result}: {miss * 100f:0.0} cm from target ({r.Target.Length() / MathF.Max(1e-4f, r.TotalLength) * 100f:0}% reach)");
        if (_mode == TargetMode.Bend) lines.Add($"bend sweep about {JointName(BendJoint())}: {BendRangeText()}");
        return string.Join("\n", lines);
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
