using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Animation;
using Silk.NET.Input;
using Silk.NET.Maths;
using Asswipe.Shared.Components.Movement;
using Asswipe.Client.Graphics.Overlay;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Drives the "AnimationEditor" screen (Editor Selector > Animation Editor).
///
/// <para>Loads any entity prototype with a mesh into a preview at <see cref="PreviewOrigin"/>, with its own orbit
/// camera, and turns the prototype's IK chains (<see cref="FabrikChainSourceComponent"/>) into editable
/// <em>effectors</em>. Effectors are stored rig-relative (metres, root rotation frame) and written into the preview's
/// chain targets every frame, so FABRIKSolverSystem solves towards them live. Effectors can be added on any bone,
/// selected from the list or by clicking their screen marker, dragged in the camera plane or nudged.</para>
///
/// <para>A pose is two things the animator sets by hand: <em>bone overrides</em> (any bone, picked in the list or by
/// clicking its joint, turned with the gizmo or typed in; see AnimationEditorSystem.Overrides.cs) and <em>effector
/// chains</em> (IK targets, each with an optional pole vector for its elbow or knee). The overrides become a working pose
/// in the <see cref="PoseCache"/> that the preview's <see cref="AnimationComponent"/> plays, AnimationEvaluationSystem
/// re-seeds rest + that pose every frame and FABRIK solves the effectors on top. "Save pose" writes exactly the overrides
/// and the chains (never the bones the IK moved) as a <see cref="PosePrototype"/> YAML into <c>Assets/Prototypes/Poses</c>
/// and registers it, so running rigs pick it up at once (their bake solves the same chains).</para>
///
/// Runs at Main / -60: before AnimationEvaluationSystem (-50), so a capture sees last frame's post-IK pose.
/// </summary>
public sealed partial class AnimationEditorSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private PoseCache _poses = default!;
    [Dependency] private AnimationEvaluationSystem _evaluation = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    public const string ScreenId = "AnimationEditor";
    public const string DefaultPrototype = "PlayerEntity";

    /// <summary>Preview stage, well above the test planet so terrain never intersects the rig.</summary>
    public static readonly Vector3D<double> PreviewOrigin = new(0.0, 5000.0, 0.0);

    private const float NudgeStep = 0.02f;
    private const float OrbitSensitivity = 0.008f;
    private const float PanSensitivity = 0.0015f;
    private const int DefaultHops = 2;

    private static readonly Vector4 MarkerColor = new(0.20f, 0.75f, 1.0f, 0.9f);
    private static readonly Vector4 MarkerSelectedColor = new(1.0f, 0.78f, 0.25f, 1.0f);
    private static readonly Vector4 MarkerDisabledColor = new(0.45f, 0.45f, 0.48f, 0.7f);
    private static readonly Vector4 RowNormal = new(0.10f, 0.10f, 0.11f, 1f);
    private static readonly Vector4 RowSelected = new(0.16f, 0.30f, 0.20f, 1f);

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    private sealed class Effector
    {
        public string Bone = string.Empty;
        public string SourceBone = string.Empty;
        public int ParentHops = DefaultHops;
        /// <summary>The source bone stays as posed; only the bones below it turn.</summary>
        public bool HoldSource;
        public Vector3 Local;          // rig frame, metres
        /// <summary>Target rotation of the bone in the rig frame (used when <see cref="UseRotation"/>).</summary>
        public Quaternion Rotation = Quaternion.Identity;
        /// <summary>The solver turns the effector bone to <see cref="Rotation"/>; off = position only.</summary>
        public bool UseRotation;
        public bool Enabled = true;
        /// <summary>Pole vector in the rig frame (metres): the elbow / knee bends toward it. Null = no pole.</summary>
        public Vector3? Pole;
    }

    // --- Screen widgets ---
    private Entity _root = Entity.Null;
    private Entity _status = Entity.Null, _protoLabel = Entity.Null, _protoInput = Entity.Null, _boneLabel = Entity.Null,
        _hopsLabel = Entity.Null, _effectorList = Entity.Null, _selectedLabel = Entity.Null, _poseLabel = Entity.Null,
        _poseInput = Entity.Null, _rotationButton = Entity.Null, _gizmoSpaceButton = Entity.Null, _propTable = Entity.Null;
    private PropertyTable? _table;
    private readonly List<PropertyTable.Row> _props = new();
    private int _propIndex;
    private readonly List<Entity> _rows = new();
    private readonly List<Entity> _markers = new();

    // --- Preview ---
    private Entity _preview = Entity.Null;
    private Entity _camera = Entity.Null;
    private readonly List<Entity> _suspendedCameras = new();
    private Entity _sun = Entity.Null; // EditorSun, alive with _camera
    private string _previewPrototype = string.Empty;
    private bool _rigReady;
    private List<FabrikChainSpec> _authoredChains = new();
    private readonly List<string> _boneNames = new();
    private readonly Dictionary<string, Entity> _boneLookup = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BonePoseSample> _capture = new(StringComparer.Ordinal);

    // --- Editing state ---
    private readonly List<Effector> _effectors = new();
    private int _selected = -1;
    private int _boneIndex;
    private int _hops = DefaultHops;
    private bool _chainsDirty;
    private int _resnapStage; // 2 = clear chains this frame, 1 = snap to the un-IK'd pose next frame
    private readonly List<string> _protoIds = new();
    private int _protoIndex;
    private readonly List<string> _poseIds = new();
    private int _poseIndex = -1;
    private int _shownPoseRevision = -1;
    private string _statusText = string.Empty;
    private bool _uiDirty = true;

    // --- Camera / drag ---
    private float _yaw, _pitch = 0.15f, _distance = 3.2f;
    private Vector3 _focusOffset = new(0f, 1.0f, 0f);
    private int _dragEffector = -1;
    private Vector3 _dragPlaneNormal;
    private Vector3D<double> _dragPlanePoint;
    private Vector3D<double> _dragOffset;

    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();

    /// <summary>Move/rotate widget on the selected effector.</summary>
    public TransformGizmo Gizmo { get; } = new();
    private const float TurnStep = 15f;

    /// <summary>The previewed rig root (Entity.Null when the editor is closed).</summary>
    public Entity PreviewEntity => _preview;
    /// <summary>The property table (tests).</summary>
    public PropertyTable? Table => _table;
    public int EffectorCount => _effectors.Count;

    public override void Update(float deltaTime)
    {
        if (_screens.CurrentScreen != ScreenId || !_screens.CurrentRoot.IsAlive())
        {
            if (_root != Entity.Null || _preview != Entity.Null) Detach();
            _pending.Clear();
            return;
        }

        if (_root != _screens.CurrentRoot)
            Attach(_screens.CurrentRoot);

        while (_pending.Count > 0)
        {
            var (action, widget, text) = _pending.Dequeue();
            Handle(action, widget, text);
        }

        if (SkeletonHierarchy.IsAlive(_preview))
        {
            if (!_rigReady) TryInitializeRig();
            if (_rigReady)
            {
                UpdateResnap();
                UpdateDrag();
                UpdateGizmo();
                UpdateBonePick();
                if (_overridesDirty) RebuildWorkingPose();
                WriteChainTargets();
            }
        }

        UpdateCamera();
        UpdateMarkers();
        DrawOverlay();

        if (_poses.Revision != _shownPoseRevision)
            RefreshPoseList();

        if (_uiDirty) RefreshUi();
        SyncDropdowns();
        BuildProps();
        _table?.Sync(_propTable, _props, _propIndex, _interaction.FocusedWidget);
    }

    // =====================================================================================================
    // Attach / detach
    // =====================================================================================================

    private void Attach(Entity root)
    {
        _root = root;
        _status = Proto.FindWidget(root, "StatusLabel");
        _protoLabel = Proto.FindWidget(root, "ProtoLabel");
        _protoInput = Proto.FindWidget(root, "ProtoInput");
        _boneLabel = Proto.FindWidget(root, "BoneLabel");
        _hopsLabel = Proto.FindWidget(root, "HopsLabel");
        _effectorList = Proto.FindWidget(root, "EffectorList");
        _selectedLabel = Proto.FindWidget(root, "SelectedLabel");
        _propTable = Proto.FindWidget(root, "PropTable");
        (_table ??= new PropertyTable(Proto, "anim", visibleRows: 16)).Detach();
        _poseLabel = Proto.FindWidget(root, "PoseLabel");
        _poseInput = Proto.FindWidget(root, "PoseIdInput");
        _rotationButton = Proto.FindWidget(root, "RotationButton");
        _gizmoSpaceButton = Proto.FindWidget(root, "GizmoSpaceButton");
        AttachOverrides(root);
        AttachDropdowns(root);
        _weaponLabel = Proto.FindWidget(root, "WeaponLabel");
        RefreshWeapons();
        AttachStrike(root);
        _rows.Clear();
        _markers.Clear();

        _protoIds.Clear();
        foreach (var id in Proto.EntityPrototypeIds)
        {
            var proto = Proto.TryGetEntityPrototype(id);
            if (proto != null && proto.Components.Keys.Any(k => string.Equals(k, "LoadMesh", StringComparison.OrdinalIgnoreCase)))
                _protoIds.Add(id);
        }
        _protoIds.Sort(StringComparer.OrdinalIgnoreCase);

        _shownPoseRevision = -1;
        EnsureCamera();

        string initial = _previewPrototype.Length > 0 ? _previewPrototype
            : _protoIds.Contains(DefaultPrototype) ? DefaultPrototype
            : _protoIds.FirstOrDefault() ?? string.Empty;

        if (initial.Length > 0) LoadPrototype(initial);
        else SetStatus("No entity prototype with a LoadMesh component is loaded.");

        _uiDirty = true;
    }

    private void Detach()
    {
        DespawnPreview();

        if (SkeletonHierarchy.IsAlive(_camera)) DespawnEntity(_camera);
        _camera = Entity.Null;
        EditorSun.Despawn(this, ref _sun);
        foreach (var camera in _suspendedCameras)
        {
            if (SkeletonHierarchy.IsAlive(camera) && camera.Has<CameraComponent>())
                camera.Get<CameraComponent>().IsActive = true;
        }
        _suspendedCameras.Clear();

        // The widgets died with the screen; forget the handles.
        _propTable = Entity.Null;
        _root = _status = _protoLabel = _protoInput = _boneLabel = _hopsLabel = _effectorList = _selectedLabel = _poseLabel = _poseInput =
            _rotationButton = _gizmoSpaceButton = Entity.Null;
        _rows.Clear();
        _markers.Clear();
        _dragEffector = -1;
        DetachOverrides();
        DetachDropdowns();
        ClearSockets();
        _weaponLabel = Entity.Null;
    }

    private void EnsureCamera()
    {
        if (SkeletonHierarchy.IsAlive(_camera)) return;

        // Only one camera may be active (CameraSystem takes the first); park the game's cameras while editing.
        _suspendedCameras.Clear();
        var query = new QueryDescription().WithAll<CameraComponent>();
        Core.World.Query(in query, (Entity entity, ref CameraComponent camera) =>
        {
            if (!camera.IsActive) return;
            camera.IsActive = false;
            _suspendedCameras.Add(entity);
        });

        if (!_sun.IsAlive()) _sun = EditorSun.Spawn(this, Proto);
        _camera = SpawnEntity();
        AddComponent(_camera, new TransformComponent());
        AddComponent(_camera, new CameraComponent { FieldOfView = 45f, NearClip = 0.05f, FarClip = 5000f, IsActive = true });
        _yaw = 0f;
        _pitch = 0.15f;
        _distance = 3.2f;
        _focusOffset = new Vector3(0f, 1.0f, 0f);
    }

    // =====================================================================================================
    // Preview rig
    // =====================================================================================================

    private void LoadPrototype(string id)
    {
        if (!Proto.HasEntityPrototype(id))
        {
            SetStatus($"Unknown entity prototype '{id}'.");
            return;
        }

        DespawnPreview();

        Entity spawned = Proto.SpawnFromPrototype(id);
        if (!SkeletonHierarchy.IsAlive(spawned))
        {
            SetStatus($"Could not spawn '{id}'.");
            return;
        }

        _preview = spawned;
        _previewPrototype = id;
        _protoIndex = Math.Max(0, _protoIds.IndexOf(id));

        // Place it on the stage, facing the camera (+Z), keeping the prototype's scale (unit conversion).
        var transform = _preview.Has<TransformComponent>() ? _preview.Get<TransformComponent>() : new TransformComponent();
        transform.Position = PreviewOrigin;
        transform.Rotation = Quaternion.Identity;
        if (_preview.Has<TransformComponent>()) _preview.Get<TransformComponent>() = transform;
        else AddComponent(_preview, transform);
        if (!_preview.Has<TransformDirtyComponent>()) AddComponent(_preview, new TransformDirtyComponent());

        // The editor owns the pose: no gameplay-driven layers, only the base pose + editor IK. No gameplay movement either:
        // CombatMovementSystem would step the preview like a character (no ground under the stage at PreviewOrigin, so it
        // fell straight away, and the orbit camera, which follows the rig, went with it), and the player's keys drove it.
        if (_preview.Has<CombatMovementComponent>())
            RemoveComponent<CombatMovementComponent>(_preview);
        if (_preview.Has<PlayerComponent>()) RemoveComponent<PlayerComponent>(_preview);
        if (_preview.Has<ProceduralLocomotionComponent>()) RemoveComponent<ProceduralLocomotionComponent>(_preview);
        if (_preview.Has<AnimationSneakComponent>()) RemoveComponent<AnimationSneakComponent>(_preview);
        if (_preview.Has<AnimationFightComponent>()) RemoveComponent<AnimationFightComponent>(_preview);
        if (!_preview.Has<AnimationComponent>()) AddComponent(_preview, new AnimationComponent());
        ref var anim = ref _preview.Get<AnimationComponent>();
        anim.Graph = default;
        anim.TargetPose = default;
        anim.Weight = 1f;

        // Keep the authored chains as effector templates; their YAML targets are not world positions, so the solver
        // must not see them before the effectors are built from the live skeleton.
        _authoredChains = new List<FabrikChainSpec>();
        if (_preview.Has<FabrikChainSourceComponent>())
        {
            ref var source = ref _preview.Get<FabrikChainSourceComponent>();
            if (source.Chains != null) _authoredChains.AddRange(source.Chains);
            source.Chains = new List<FabrikChainSpec>();
        }
        else
        {
            AddComponent(_preview, new FabrikChainSourceComponent { Chains = new List<FabrikChainSpec>(), Constraints = new List<IKBoneConstraint>() });
        }

        EquipPreview();

        _rigReady = false;
        _effectors.Clear();
        _selected = -1;
        _boneNames.Clear();
        _boneIndex = 0;
        _resnapStage = 0;
        _dragEffector = -1;

        SetStatus($"Loading '{id}'...");
        _uiDirty = true;
    }

    private void DespawnPreview()
    {
        ClearSockets();
        if (SkeletonHierarchy.IsAlive(_preview))
        {
            _evaluation.InvalidateRig(_preview);
            DespawnEntity(_preview);
        }

        _preview = Entity.Null;
        _rigReady = false;
        _effectors.Clear();
        _selected = -1;
    }

    /// <summary>Once the skeleton exists and has been evaluated once: list bones and build effectors from the authored chains.</summary>
    private void TryInitializeRig()
    {
        if (_evaluation.GetRestPose(_preview) == null) return; // skeleton not spawned / not evaluated yet

        SkeletonHierarchy.BuildBoneNameMap(_preview, _boneLookup);
        var ordered = new List<Entity>();
        SkeletonHierarchy.CollectSubtree(_preview, ordered, includeRoot: false, bonesOnly: true);
        _boneNames.Clear();
        foreach (var bone in ordered)
        {
            string name = bone.Get<BoneComponent>().BoneName;
            if (!string.IsNullOrEmpty(name) && !_boneNames.Contains(name)) _boneNames.Add(name);
        }

        var frame = PoseAuthoring.GetRigFrame(_preview);
        _effectors.Clear();
        foreach (var chain in _authoredChains)
        {
            if (string.IsNullOrWhiteSpace(chain.EndEffectorBone) || !_boneLookup.ContainsKey(chain.EndEffectorBone)) continue;
            _effectors.Add(new Effector
            {
                Bone = chain.EndEffectorBone,
                SourceBone = chain.SourceBone ?? string.Empty,
                ParentHops = chain.MaxChainLength > 0 ? chain.MaxChainLength : DefaultHops,
                HoldSource = chain.HoldSource,
                Local = frame.ToLocal(BoneWorldPosition(chain.EndEffectorBone)),
                Enabled = true
            });
        }

        // The preview's own pose (if it starts with one) becomes the overrides and effectors; otherwise the overrides carry
        // over from the previous preview where its bones exist here.
        ref var anim = ref _preview.Get<AnimationComponent>();
        if (anim.CurrentPose.IsValid && anim.CurrentPose.Id != WorkingPoseId && Proto.TryIndex<PosePrototype>(anim.CurrentPose.Id!) is { } pose)
        {
            LoadOverridesFrom(pose);
            if (pose.Effectors.Count > 0) ApplyPoseEffectors(pose);
            else if (_overrides.Count > 0) _resnapStage = 2; // effectors onto the posed bones, not the rest pose
        }
        else
        {
            _overrides.RemoveAll(o => !_boneLookup.ContainsKey(o.Bone));
            _selectedOverride = -1;
            if (_overrides.Count > 0) _resnapStage = 2;
        }
        _overridesDirty = true;

        _selected = _effectors.Count > 0 ? 0 : -1;
        _boneIndex = _effectors.Count > 0 ? Math.Max(0, _boneNames.IndexOf(_effectors[0].Bone)) : 0;
        _chainsDirty = true;
        _rigReady = true;
        SetStatus($"{_previewPrototype}: {_boneNames.Count} bones, {_effectors.Count} effectors");
        _uiDirty = true;
    }

    private Vector3D<double> BoneWorldPosition(string bone)
    {
        if (!_boneLookup.TryGetValue(bone, out var entity) || !SkeletonHierarchy.IsAlive(entity))
            return PreviewOrigin;
        return SkeletonHierarchy.ComputeWorldMatrix(entity).GetTranslation();
    }

    private void ApplyPoseEffectors(PosePrototype pose)
    {
        _effectors.Clear();
        foreach (var e in pose.Effectors)
        {
            if (string.IsNullOrWhiteSpace(e.Bone) || !_boneLookup.ContainsKey(e.Bone)) continue;
            _effectors.Add(new Effector
            {
                Bone = e.Bone,
                SourceBone = e.SourceBone ?? string.Empty,
                ParentHops = Math.Max(1, e.ParentHops),
                HoldSource = e.HoldSource,
                Local = e.Target,
                Enabled = true,
                UseRotation = e.Rotation.HasValue,
                Rotation = e.Rotation is { } r ? Quaternion.Normalize(r) : Quaternion.Identity,
                Pole = e.Pole
            });
        }
        _selected = _effectors.Count > 0 ? 0 : -1;
        _chainsDirty = true;
    }

    /// <summary>Rebuilds the preview's chain list from the enabled effectors, then writes their world targets every frame.</summary>
    private void WriteChainTargets()
    {
        if (_resnapStage > 0 || !_preview.Has<FabrikChainSourceComponent>()) return;

        ref var source = ref _preview.Get<FabrikChainSourceComponent>();
        if (_chainsDirty || source.Chains == null)
        {
            var chains = new List<FabrikChainSpec>(_effectors.Count);
            foreach (var e in _effectors)
            {
                if (!e.Enabled) continue;
                bool hasSource = !string.IsNullOrWhiteSpace(e.SourceBone);
                var spec = new FabrikChainSpec
                {
                    EndEffectorBone = e.Bone,
                    SourceBone = hasSource ? e.SourceBone : string.Empty,
                    MaxChainLength = hasSource ? 0 : Math.Max(1, e.ParentHops),
                    HoldSource = hasSource && e.HoldSource,
                    Iterations = 16,
                    Tolerance = 0.0005f,
                    TargetRotation = Quaternion.Identity,
                    HasTargetRotation = e.UseRotation,
                    ResolvedEntities = new List<Entity>(8)
                };
                // The effector's own bones (source bone or hops, held source) always win: they are what the user picked
                // here and what the saved pose bakes with. They used to be replaced by the prototype's chain for the same
                // bone, so editing a hand's or foot's source bone or hops did nothing. A chain authored in the IK
                // Constraints Editor for this bone still lends its solver tuning (soft reach, socket, wrist limit).
                foreach (var authored in _authoredChains)
                {
                    if (authored.EndEffectorBone != e.Bone) continue;
                    FabrikChainSpec.CopyTuning(authored, ref spec);
                    break;
                }
                chains.Add(spec);
            }
            source.Chains = chains;
            _chainsDirty = false;
        }

        var frame = PoseAuthoring.GetRigFrame(_preview);
        int c = 0;
        foreach (var e in _effectors)
        {
            if (!e.Enabled) continue;
            if (c >= source.Chains.Count) break;
            var spec = source.Chains[c];
            spec.TargetPosition = frame.ToWorld(e.Local);
            // Effector rotations are stored in the rig frame; the solver wants world.
            spec.HasTargetRotation = e.UseRotation;
            spec.TargetRotation = e.UseRotation ? Quaternion.Normalize(Quaternion.Concatenate(e.Rotation, frame.Rotation)) : Quaternion.Identity;
            spec.HasPole = e.Pole.HasValue;
            spec.PolePosition = e.Pole is { } pole ? frame.ToWorld(pole) : default;
            source.Chains[c] = spec;
            c++;
        }
    }

    /// <summary>Two-frame reset: drop IK for one evaluation, then snap every effector onto its bone in the plain pose.</summary>
    private void UpdateResnap()
    {
        if (_resnapStage == 2)
        {
            if (_preview.Has<FabrikChainSourceComponent>())
                _preview.Get<FabrikChainSourceComponent>().Chains = new List<FabrikChainSpec>();
            _resnapStage = 1;
        }
        else if (_resnapStage == 1)
        {
            var frame = PoseAuthoring.GetRigFrame(_preview);
            foreach (var e in _effectors)
            {
                e.Local = frame.ToLocal(BoneWorldPosition(e.Bone));
                e.Rotation = BoneRigRotation(e.Bone, frame);
            }
            _resnapStage = 0;
            _chainsDirty = true;
            _uiDirty = true;
        }
    }

    // =====================================================================================================
    // Actions
    // =====================================================================================================

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("anim:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith("anim:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    public void Handle(string action, Entity widget = default, string text = "")
    {
        _uiDirty = true;
        if (_table != null)
        {
            BuildProps();
            if (_table.TryHandle(action, widget, text, _props, out int row, out _))
            {
                _propIndex = row;
                return;
            }
        }

        if (action.StartsWith("anim:strike-", StringComparison.Ordinal) && HandleStrike(action, text)) return;

        if (action.StartsWith("anim:override-", StringComparison.Ordinal) || action.StartsWith("anim:pole-", StringComparison.Ordinal))
        {
            HandleOverride(action, widget);
            return;
        }

        if (action.StartsWith("anim:nudge:", StringComparison.Ordinal))
        {
            Nudge(action["anim:nudge:".Length..]);
            return;
        }

        if (action.StartsWith("anim:turn:", StringComparison.Ordinal))
        {
            Turn(action["anim:turn:".Length..]);
            return;
        }

        switch (action)
        {
            case "anim:proto-prev":
            case "anim:proto-next":
                if (_protoIds.Count == 0) break;
                _protoIndex = (_protoIndex + (action.EndsWith("next") ? 1 : -1) + _protoIds.Count) % _protoIds.Count;
                LoadPrototype(_protoIds[_protoIndex]);
                break;

            case "anim:proto-input":
            case "anim:proto-load":
            {
                string id = (action == "anim:proto-input" ? text : GetText(_protoInput)).Trim();
                LoadPrototype(id.Length > 0 ? id : _previewPrototype);
                break;
            }

            case "anim:proto-dropdown": ToggleDropdown(_protoDrop); break;
            case "anim:bone-dropdown": ToggleDropdown(_boneDrop); break;
            case "anim:weapon-dropdown": ToggleDropdown(_weaponDrop); break;
            case "anim:weapon-prev": StepWeapon(-1); break;
            case "anim:weapon-next": StepWeapon(1); break;
            case "anim:drop-pick": PickFromDropdown(widget); break;

            case "anim:bone-prev":
            case "anim:bone-next":
                if (_boneNames.Count == 0) break;
                _boneIndex = (_boneIndex + (action.EndsWith("next") ? 1 : -1) + _boneNames.Count) % _boneNames.Count;
                break;

            case "anim:hops-dec": _hops = Math.Max(1, _hops - 1); break;
            case "anim:hops-inc": _hops = Math.Min(16, _hops + 1); break;

            case "anim:effector-add":
                AddEffector();
                break;

            case "anim:effector-select":
                if (widget.IsAlive() && widget.Has<ListRowComponent>())
                    Select(widget.Get<ListRowComponent>().Index);
                break;

            case "anim:effector-remove":
                if (!HasSelection()) break;
                SetStatus($"Removed effector '{_effectors[_selected].Bone}'.");
                _effectors.RemoveAt(_selected);
                _selected = Math.Min(_selected, _effectors.Count - 1);
                _chainsDirty = true;
                break;

            case "anim:effector-toggle":
                if (!HasSelection()) break;
                _effectors[_selected].Enabled = !_effectors[_selected].Enabled;
                _chainsDirty = true;
                break;

            case "anim:effector-snap":
                if (!HasSelection() || !_rigReady) break;
                {
                    var frame = PoseAuthoring.GetRigFrame(_preview);
                    _effectors[_selected].Local = frame.ToLocal(BoneWorldPosition(_effectors[_selected].Bone));
                    _effectors[_selected].Rotation = BoneRigRotation(_effectors[_selected].Bone, frame);
                }
                break;

            case "anim:rot-toggle":
                if (!HasSelection() || !_rigReady) break;
                {
                    var e = _effectors[_selected];
                    // Turning it on starts from where the bone is now, so nothing jumps.
                    if (!e.UseRotation) e.Rotation = BoneRigRotation(e.Bone, PoseAuthoring.GetRigFrame(_preview));
                    e.UseRotation = !e.UseRotation;
                    _chainsDirty = true;
                    SetStatus(e.UseRotation ? $"'{e.Bone}' now follows its effector's rotation too." : $"'{e.Bone}' effector is position-only.");
                }
                break;

            case "anim:gizmo-space":
                Gizmo.Local = !Gizmo.Local;
                SetStatus(Gizmo.Local ? "Gizmo axes follow the effector's rotation." : "Gizmo axes are the world axes.");
                break;

            case "anim:effectors-chains":
                ChainEffectorsFromPose();
                break;

            case "anim:effectors-reset":
                if (_rigReady) _resnapStage = 2;
                SetStatus("Effectors reset to the pose without IK.");
                break;

            case "anim:pose-prev":
            case "anim:pose-next":
                if (_poseIds.Count == 0) break;
                _poseIndex = (_poseIndex + (action.EndsWith("next") ? 1 : -1) + _poseIds.Count) % _poseIds.Count;
                _poseDrop.Open = false;
                break;

            case "anim:pose-dropdown":
                ToggleDropdown(_poseDrop);
                break;

            case "anim:pose-load":
                if (_poseIndex >= 0 && _poseIndex < _poseIds.Count) LoadPose(_poseIds[_poseIndex]);
                break;

            case "anim:pose-rest":
                LoadPose(null);
                break;

            case "anim:pose-save":
            {
                string id = (text.Length > 0 ? text : GetText(_poseInput)).Trim();
                SavePose(id);
                break;
            }
        }
    }

    private bool HasSelection() => _selected >= 0 && _selected < _effectors.Count;

    private void Select(int index)
    {
        if (index < 0 || index >= _effectors.Count) return;
        _selected = index;
        _selectedOverride = -1;
        int bone = _boneNames.IndexOf(_effectors[index].Bone);
        if (bone >= 0) _boneIndex = bone;
    }

    private void AddEffector()
    {
        if (!_rigReady || _boneNames.Count == 0)
        {
            SetStatus("The preview skeleton is not ready yet.");
            return;
        }

        string bone = _boneNames[Math.Clamp(_boneIndex, 0, _boneNames.Count - 1)];
        int existing = _effectors.FindIndex(e => e.Bone == bone);
        if (existing >= 0)
        {
            _selected = existing;
            _selectedOverride = -1;
            SetStatus($"'{bone}' already has an effector; selected it.");
            return;
        }

        // Reuse the prototype's authored chain for that bone when there is one (source bone, joint limits).
        var authored = _authoredChains.FirstOrDefault(c => c.EndEffectorBone == bone);
        _effectors.Add(new Effector
        {
            Bone = bone,
            SourceBone = authored.EndEffectorBone == bone ? authored.SourceBone ?? string.Empty : string.Empty,
            HoldSource = authored.EndEffectorBone == bone && authored.HoldSource,
            ParentHops = _hops,
            Local = PoseAuthoring.GetRigFrame(_preview).ToLocal(BoneWorldPosition(bone)),
            Enabled = true
        });
        _selected = _effectors.Count - 1;
        _selectedOverride = -1;
        _chainsDirty = true;
        SetStatus($"Added effector '{bone}' ({_hops} parent hops). Drag its marker to pose.");
    }

    /// <summary>
    /// One effector per chain the character's prototype authors (hips-chest, chest-hands, chest-head, hips-feet), each
    /// with that chain's source and hold, placed where its bone is in the pose shown now (with its rotation), replacing
    /// the effectors there were. Saving then gives the pose the full chain set without changing how it looks.
    /// </summary>
    public int ChainEffectorsFromPose()
    {
        if (!_rigReady || _authoredChains.Count == 0) { SetStatus("No authored chains on the preview."); return 0; }
        var frame = PoseAuthoring.GetRigFrame(_preview);
        var made = new List<Effector>();
        foreach (var chain in _authoredChains)
        {
            string bone = chain.EndEffectorBone;
            if (string.IsNullOrEmpty(bone) || !_boneLookup.ContainsKey(bone) || made.Any(m => m.Bone == bone)) continue;
            made.Add(new Effector
            {
                Bone = bone,
                SourceBone = chain.SourceBone ?? string.Empty,
                HoldSource = chain.HoldSource,
                ParentHops = string.IsNullOrEmpty(chain.SourceBone) ? Math.Max(1, chain.MaxChainLength - 1) : DefaultHops,
                Local = frame.ToLocal(BoneWorldPosition(bone)),
                Rotation = BoneRigRotation(bone, frame),
                UseRotation = true,
                Enabled = true
            });
        }
        _effectors.Clear();
        _effectors.AddRange(made);
        _selected = _effectors.Count > 0 ? 0 : -1;
        _chainsDirty = true;
        _resnapStage = 2; // placed on the pose as it is without any IK (no leftover effectors pulling it), next frames
        SetStatus($"{made.Count} effectors, one per chain, from the current pose. Save to keep them.");
        return made.Count;
    }

    /// <summary>Saves the shown pose under <paramref name="id"/> (tests, batch authoring).</summary>
    public void SaveCurrentPose(string id) => SavePose(id);

    private void Nudge(string axis)
    {
        if (!HasSelection() || axis.Length != 2) return;
        float sign = axis[1] == '-' ? -1f : 1f;
        Vector3 delta = axis[0] switch
        {
            'x' => Vector3.UnitX,
            'y' => Vector3.UnitY,
            'z' => Vector3.UnitZ,
            _ => Vector3.Zero
        } * (NudgeStep * sign);
        _effectors[_selected].Local += delta;
    }

    /// <summary>Turns the selected effector about one of the gizmo's axes (rotation buttons), switching its rotation on.</summary>
    private void Turn(string axis)
    {
        if (!HasSelection() || !_rigReady || axis.Length != 2) return;
        int i = axis[0] switch { 'x' => 0, 'y' => 1, 'z' => 2, _ => -1 };
        if (i < 0) return;
        var e = _effectors[_selected];
        var frame = PoseAuthoring.GetRigFrame(_preview);
        if (!e.UseRotation) { e.Rotation = BoneRigRotation(e.Bone, frame); e.UseRotation = true; _chainsDirty = true; }
        Quaternion world = Quaternion.Concatenate(e.Rotation, frame.Rotation);
        world = Gizmo.Turn(world, i, axis[1] == '-' ? -TurnStep : TurnStep);
        e.Rotation = Quaternion.Normalize(Quaternion.Concatenate(world, Quaternion.Inverse(frame.Rotation)));
    }

    /// <summary>World rotation of a bone (local rotations up the hierarchy, like the solver).</summary>
    private Quaternion BoneWorldRotation(string bone)
    {
        if (!_boneLookup.TryGetValue(bone, out var entity) || !SkeletonHierarchy.IsAlive(entity)) return Quaternion.Identity;
        Quaternion q = Quaternion.Identity;
        Entity current = entity;
        for (int depth = 0; depth <= SkeletonHierarchy.MaxDepth && SkeletonHierarchy.IsAlive(current); depth++)
        {
            if (current.Has<TransformComponent>())
            {
                var r = current.Get<TransformComponent>().Rotation;
                if (r.LengthSquared() > 1e-12f) q = Quaternion.Concatenate(q, Quaternion.Normalize(r));
            }
            if (!SkeletonHierarchy.TryGetParent(current, out var parent)) break;
            current = parent;
        }
        return Quaternion.Normalize(q);
    }

    /// <summary>A bone's current rotation in the rig frame (what an effector rotation is stored as).</summary>
    private Quaternion BoneRigRotation(string bone, PoseAuthoring.RigFrame frame) =>
        Quaternion.Normalize(Quaternion.Concatenate(BoneWorldRotation(bone), Quaternion.Inverse(frame.Rotation)));

    /// <summary>World pose the gizmo shows for an effector: its target, and its target rotation (or the bone's when off).</summary>
    public bool TryGetEffectorWorldPose(int index, out Vector3D<double> position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        if (!_rigReady || index < 0 || index >= _effectors.Count) return false;
        var frame = PoseAuthoring.GetRigFrame(_preview);
        var e = _effectors[index];
        position = frame.ToWorld(e.Local);
        rotation = e.UseRotation ? Quaternion.Normalize(Quaternion.Concatenate(e.Rotation, frame.Rotation)) : BoneWorldRotation(e.Bone);
        return true;
    }

    /// <summary>World position of the editor camera (gizmo sizing).</summary>
    /// <summary>Loads a pose by id as the base pose (as picking it in the list and pressing Load).</summary>
    public void LoadPoseById(string? id)
    {
        if (id != null) { int i = _poseIds.IndexOf(id); if (i >= 0) _poseIndex = i; }
        LoadPose(id);
    }

    /// <summary>Points the viewport at a bone from <paramref name="distance"/> (yaw/pitch in radians, yaw 0 = in front).</summary>
    /// <paramref name="sideways"/> (m) moves the view so the bone sits that far right of the screen centre.
    public void FrameBone(string bone, float distance, float yaw, float pitch, float sideways = 0f)
    {
        if (!SkeletonHierarchy.IsAlive(_preview) || !_boneLookup.ContainsKey(bone)) return;
        _distance = Math.Clamp(distance, 0.1f, 40f);
        _yaw = yaw;
        _pitch = pitch;
        CameraBasis(out _, out Vector3 right, out _);
        _focusOffset = (BoneWorldPosition(bone) - PoseAuthoring.GetRigFrame(_preview).Origin).ToFloat() - right * sideways;
    }

    /// <summary>The names of the effectors, in solve order, with their source bones (tests, debug).</summary>
    public IEnumerable<(string Bone, string Source, bool Hold)> EffectorChains => _effectors.Select(e => (e.Bone, e.SourceBone, e.HoldSource));

    public Vector3D<double> CameraPosition => SkeletonHierarchy.IsAlive(_camera) ? _camera.Get<TransformComponent>().Position : PreviewOrigin;

    /// <summary>Selected effector index, its bone, and whether it drives rotation (tests, tools).</summary>
    public int SelectedEffector => _selected;
    public string SelectedBone => HasSelection() ? _effectors[_selected].Bone : string.Empty;
    public bool SelectedUsesRotation => HasSelection() && _effectors[_selected].UseRotation;

    /// <summary>Runs an editor action by name (buttons, console and tests use the same path).</summary>
    public void Run(string action, string text = "") => Handle(action, Entity.Null, text);

    /// <summary>World rotation of a bone in the preview (tests).</summary>
    public Quaternion PreviewBoneRotation(string bone) => BoneWorldRotation(bone);

    /// <summary>The pose picked in the pose list (tests).</summary>
    public string CurrentPoseLabel => _poseIndex >= 0 && _poseIndex < _poseIds.Count ? _poseIds[_poseIndex] : string.Empty;

    /// <summary>Selects the effector on a bone (tests).</summary>
    public bool SelectEffector(string bone)
    {
        int i = _effectors.FindIndex(x => x.Bone == bone);
        if (i < 0) return false;
        Select(i);
        _uiDirty = true;
        return true;
    }

    /// <summary>
    /// The gizmo on the selected effector: arrows move the target along an axis, rings turn it (and switch the effector's
    /// rotation on). The centre is the marker, which keeps its camera-plane drag.
    /// </summary>
    private void UpdateGizmo()
    {
        if (HasOverrideSelection()) { UpdateOverrideGizmo(); return; }
        if (HasSelection() && _gizmoOnPole && _effectors[_selected].Pole.HasValue) { UpdatePoleGizmo(); return; }
        if (!HasSelection() || !_effectors[_selected].Enabled) { return; }
        if (!TryGetEffectorWorldPose(_selected, out var pos, out var rot)) return;
        bool allow = _dragEffector < 0 && !Input.IsMouseCapturedByUi;
        Gizmo.ShowMove = true;
        Gizmo.ShowRotate = true;
        var before = rot;
        if (!Gizmo.Update(ref pos, ref rot, CameraPosition, allow)) return;

        var e = _effectors[_selected];
        var frame = PoseAuthoring.GetRigFrame(_preview);
        e.Local = frame.ToLocal(pos);
        if (Gizmo.Active is TransformGizmo.Handle.RotateX or TransformGizmo.Handle.RotateY or TransformGizmo.Handle.RotateZ)
        {
            if (!e.UseRotation) { e.UseRotation = true; _chainsDirty = true; }
            e.Rotation = Quaternion.Normalize(Quaternion.Concatenate(rot, Quaternion.Inverse(frame.Rotation)));
        }
        _uiDirty = true;
    }

    /// <summary>
    /// Loads a saved pose into the editor: its bone entries become the overrides, its effectors (with their poles) the
    /// effectors, its hand shapes the hands. Null: back to the rest pose (no overrides). The preview plays the working
    /// pose built from the overrides, never the saved pose itself, so what is edited is what is shown.
    /// </summary>
    private void LoadPose(string? id)
    {
        if (!SkeletonHierarchy.IsAlive(_preview) || !_preview.Has<AnimationComponent>()) return;

        var pose = id != null ? Proto.TryIndex<PosePrototype>(id) : null;
        if (id != null && pose == null) { SetStatus($"Unknown pose '{id}'."); return; }
        _handL = pose?.HandL ?? string.Empty;
        _handR = pose?.HandR ?? string.Empty;
        _strikeDistance = pose?.Strike?.Distance ?? 0f;
        if (pose != null) LoadOverridesFrom(pose);
        else { _overrides.Clear(); _selectedOverride = -1; }
        _overridesDirty = true;
        _loadedPoseId = id ?? string.Empty;

        if (pose != null && pose.Effectors.Count > 0 && _rigReady)
        {
            ApplyPoseEffectors(pose);
            SetStatus($"Loaded pose '{id}': {_overrides.Count} bone overrides, {pose.Effectors.Count} effectors.");
        }
        else
        {
            if (_rigReady) _resnapStage = 2; // effectors follow the new base pose
            SetStatus(id == null ? "Back to the rest pose (no overrides)." : $"Loaded pose '{id}': {_overrides.Count} bone overrides.");
        }
    }

    // =====================================================================================================
    // Baked finger poses (per pose, per hand)
    // =====================================================================================================
    private string _handL = string.Empty, _handR = string.Empty;

    /// <summary>The current pose's left / right hand shape (a Hand_ pose id; empty = the pose's own fingers).</summary>
    public string HandL => _handL;
    public string HandR => _handR;

    /// <summary>Hand-shape choices: the pose's own fingers, then every pose whose id starts with "Hand_".</summary>
    public List<string> HandChoices()
    {
        var list = new List<string> { string.Empty };
        list.AddRange(_poseIds.Where(p => p.StartsWith("Hand_", StringComparison.Ordinal)).OrderBy(p => p, StringComparer.Ordinal));
        return list;
    }

    private static string HandLabel(string id) => id.Length == 0 ? "(pose's own fingers)" : id;

    private string StepHand(string current, int d)
    {
        var choices = HandChoices();
        int i = Math.Max(0, choices.IndexOf(current));
        return choices[((i + d) % choices.Count + choices.Count) % choices.Count];
    }

    private bool TrySetHand(bool left, string text)
    {
        string t = text.Trim();
        if (t.Length == 0 || t == "-") { SetHandShape(left, string.Empty); return true; }
        string? match = HandChoices().FirstOrDefault(c => string.Equals(c, t, StringComparison.OrdinalIgnoreCase))
                        ?? HandChoices().FirstOrDefault(c => string.Equals(c, "Hand_" + t, StringComparison.OrdinalIgnoreCase));
        if (match == null) { SetStatus($"No hand pose '{t}' (hand poses are the poses named Hand_...)."); return false; }
        SetHandShape(left, match);
        return true;
    }

    /// <summary>
    /// Sets a hand's baked finger pose. It shows on the preview at once (the loaded pose bakes again with it) and is
    /// written with the pose on save.
    /// </summary>
    public void SetHandShape(bool left, string id)
    {
        if (left) _handL = id ?? string.Empty; else _handR = id ?? string.Empty;
        _overridesDirty = true; // the working pose bakes again with the new hand shape
        SetStatus($"{(left ? "Left" : "Right")} hand: {HandLabel(id ?? string.Empty)}. Save the pose to keep it.");
        _uiDirty = true;
    }

    private void SavePose(string id)
    {
        if (!PoseAuthoring.IsValidPoseId(id))
        {
            SetStatus("Pose ids may use letters, digits, '_', '-' and '.'.");
            return;
        }

        if (!_rigReady || !SkeletonHierarchy.IsAlive(_preview))
        {
            SetStatus("Nothing to save: the preview skeleton is not ready.");
            return;
        }
        if (id.StartsWith("__", StringComparison.Ordinal))
        {
            SetStatus("Pose ids starting with '__' are reserved for the editor.");
            return;
        }

        var effectors = _effectors.Where(e => e.Enabled).Select(e => new PoseEffectorEntry
        {
            Bone = e.Bone,
            SourceBone = e.SourceBone,
            ParentHops = e.ParentHops,
            HoldSource = e.HoldSource && e.SourceBone.Length > 0,
            Target = e.Local,
            Rotation = e.UseRotation ? e.Rotation : null,
            Pole = e.Pole
        });

        // Only what the animator set: the overridden bones and the chains. The bones the chains move are solved again
        // wherever the pose is baked, so capturing them would only freeze this preview's IK result into the file.
        var pose = PoseAuthoring.BuildFromOverrides(id, _previewPrototype, OverrideEntries(), effectors);
        pose.HandL = _handL;
        pose.HandR = _handR;
        // A strike pose: the band its striking limbs are in, those limbs and their offsets, and the strike distance.
        pose.Strike = CaptureStrike();

        try
        {
            string sourcePath = PoseAuthoring.Save(pose, PoseAuthoring.ResolveSourcePrototypesDirectory());
            // Keep the copy next to the executable in step too, so a restart without a rebuild still sees it.
            string runtimeDir = Path.GetFullPath("Assets/Prototypes");
            if (Directory.Exists(runtimeDir) && !string.Equals(Path.GetDirectoryName(Path.GetDirectoryName(sourcePath)), runtimeDir, StringComparison.Ordinal))
                PoseAuthoring.Save(pose, runtimeDir);

            _poses.Register(pose);
            _loadedPoseId = id;
            string strikeNote = pose.Strike is { } st ? $", strike {st.Band} with {string.Join(" + ", st.Effectors.Select(e => e.Bone))}" : "";
            SetStatus($"Saved '{id}' ({pose.Bones.Count} bone overrides, {pose.Effectors.Count} chains{strikeNote}) to {sourcePath}");
        }
        catch (Exception ex)
        {
            LogError($"Saving pose '{id}' failed: {ex.Message}");
            SetStatus($"Save failed: {ex.Message}");
        }
    }

    // =====================================================================================================
    // Viewport: camera, markers, dragging
    // =====================================================================================================

    private Vector3D<double> Focus =>
        (SkeletonHierarchy.IsAlive(_preview) ? PoseAuthoring.GetRigFrame(_preview).Origin : PreviewOrigin) + _focusOffset.ToDouble();

    private void UpdateCamera()
    {
        if (!SkeletonHierarchy.IsAlive(_camera)) return;

        bool uiCaptured = Input.IsMouseCapturedByUi || _dragEffector >= 0 || Gizmo.Dragging;
        Vector2 mouseDelta = Input.MouseDelta;

        if (!uiCaptured && Input.IsMouseButtonDown(MouseButton.Right))
        {
            _yaw -= mouseDelta.X * OrbitSensitivity;
            _pitch = Math.Clamp(_pitch + mouseDelta.Y * OrbitSensitivity, -1.45f, 1.45f);
        }

        if (!uiCaptured && Input.IsMouseButtonDown(MouseButton.Middle))
        {
            CameraBasis(out _, out Vector3 right, out Vector3 up);
            _focusOffset += (-right * mouseDelta.X + up * mouseDelta.Y) * (PanSensitivity * _distance);
        }

        if (!uiCaptured && MathF.Abs(Input.ScrollDelta.Y) > 0.0001f)
            _distance = Math.Clamp(_distance * MathF.Max(0.1f, 1f - Input.ScrollDelta.Y * 0.12f), 0.3f, 40f);

        CameraBasis(out Vector3 forward, out Vector3 r, out Vector3 u);
        Vector3D<double> eye = Focus - (forward * _distance).ToDouble();

        // Rows are the camera's basis vectors (row-vector convention); the camera looks down its local -Z.
        var look = new Matrix4x4(
            r.X, r.Y, r.Z, 0,
            u.X, u.Y, u.Z, 0,
            -forward.X, -forward.Y, -forward.Z, 0,
            0, 0, 0, 1);

        ref var transform = ref _camera.Get<TransformComponent>();
        transform.Position = eye;
        transform.Rotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(look));
        transform.Scale = Vector3.One;
        transform.WorldMatrix = transform.LocalMatrix; // no parent: world = local, visible to CameraSystem this frame
        EditorSun.Follow(_sun, transform.Rotation);
    }

    private void CameraBasis(out Vector3 forward, out Vector3 right, out Vector3 up)
    {
        float cosPitch = MathF.Cos(_pitch);
        // Camera sits at +Z of the focus for yaw 0 (the rig faces +Z), looking back towards it.
        Vector3 offset = new(cosPitch * MathF.Sin(_yaw), MathF.Sin(_pitch), cosPitch * MathF.Cos(_yaw));
        forward = Vector3.Normalize(-offset);
        right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        up = Vector3.Cross(right, forward);
    }

    private void UpdateMarkers()
    {
        if (!_root.IsAlive()) return;

        // Grow the pool on demand (markers are children of the screen root and die with it).
        while (_markers.Count < _effectors.Count)
        {
            Entity marker = Proto.SpawnWidget("AnimEditorEffectorMarker", parent: _root);
            if (marker == Entity.Null) break;
            _markers.Add(marker);
        }

        var frame = SkeletonHierarchy.IsAlive(_preview) ? PoseAuthoring.GetRigFrame(_preview) : default;
        Vector2 viewport = new(Input.FramebufferSize.X, Input.FramebufferSize.Y);

        for (int i = 0; i < _markers.Count; i++)
        {
            Entity marker = _markers[i];
            if (!marker.IsAlive()) continue;

            bool visible = i < _effectors.Count && _rigReady && TryProject(frame.ToWorld(_effectors[i].Local), viewport, out Vector2 screen)
                ? SetMarkerPosition(marker, screen)
                : false;

            marker.Get<WidgetComponent>().Visible = visible;
            if (!visible) continue;

            marker.Get<ListRowComponent>().Index = i;
            marker.Get<WidgetPanelComponent>().Color = !_effectors[i].Enabled ? MarkerDisabledColor
                : i == _selected ? MarkerSelectedColor
                : MarkerColor;
        }
    }

    private static readonly Vector4 BoneLinkColor = new(0.75f, 0.8f, 0.9f, 0.6f);
    private static readonly Vector4 EffectorLinkColor = new(0.20f, 0.75f, 1.0f, 0.9f);

    /// <summary>Overlay drawing for tests / tools.</summary>
    public OverlayPen Pen { get; } = new();
    private readonly List<Entity> _overlayBones = new();

    /// <summary>
    /// Skeleton links and a line from each effector's bone to its target, drawn directly on top of the view.
    /// </summary>
    private void DrawOverlay()
    {
        if (!_root.IsAlive()) return;
        Pen.Begin(this, _root);
        if (!_rigReady || !SkeletonHierarchy.IsAlive(_preview)) return;

        _overlayBones.Clear();
        SkeletonHierarchy.CollectSubtree(_preview, _overlayBones, includeRoot: false, bonesOnly: true);
        foreach (var bone in _overlayBones)
        {
            if (!SkeletonHierarchy.TryGetParent(bone, out var parent) || !parent.Has<BoneComponent>()) continue;
            Pen.Line(parent.Get<TransformComponent>().WorldMatrix.GetTranslation(), bone.Get<TransformComponent>().WorldMatrix.GetTranslation(), BoneLinkColor, 1.5f);
        }

        var frame = PoseAuthoring.GetRigFrame(_preview);
        for (int i = 0; i < _effectors.Count; i++)
        {
            var e = _effectors[i];
            if (!e.Enabled) continue;
            Pen.Line(BoneWorldPosition(e.Bone), frame.ToWorld(e.Local), i == _selected ? MarkerSelectedColor : EffectorLinkColor, i == _selected ? 2.5f : 1.5f);
        }

        DrawOverrideOverlay(frame);
        DrawStrikeZones(frame);

        if (HasOverrideSelection())
        {
            if (TryGetOverrideGizmoPose(out var op, out var orot)) Gizmo.Draw(Pen, op, orot, CameraPosition);
        }
        else if (HasSelection() && _gizmoOnPole && _effectors[_selected].Pole is { } pole)
            Gizmo.Draw(Pen, frame.ToWorld(pole), frame.Rotation, CameraPosition);
        else if (HasSelection() && _effectors[_selected].Enabled && TryGetEffectorWorldPose(_selected, out var gp, out var gr))
            Gizmo.Draw(Pen, gp, gr, CameraPosition);
    }

    private static bool SetMarkerPosition(Entity marker, Vector2 screen)
    {
        marker.Get<WidgetRectComponent>().Position = screen;
        return true;
    }

    private void UpdateDrag()
    {
        // Start: a marker went down this frame.
        if (_dragEffector < 0)
        {
            for (int i = 0; i < _markers.Count && i < _effectors.Count; i++)
            {
                Entity marker = _markers[i];
                if (!marker.IsAlive() || !marker.Get<WidgetComponent>().Visible) continue;
                if (!marker.Get<WidgetInteractableComponent>().IsPressed) continue;

                var frame = PoseAuthoring.GetRigFrame(_preview);
                CameraBasis(out Vector3 forward, out _, out _);
                _dragEffector = i;
                _selected = i;
                _selectedOverride = -1;
                _dragPlaneNormal = forward;
                _dragPlanePoint = frame.ToWorld(_effectors[i].Local);
                _dragOffset = TryMouseRay(out var origin, out var dir) && IntersectPlane(origin, dir, _dragPlanePoint, _dragPlaneNormal, out var hit)
                    ? _dragPlanePoint - hit
                    : Vector3D<double>.Zero;
                _uiDirty = true;
                break;
            }
            return;
        }

        bool stillPressed = _dragEffector < _markers.Count && _markers[_dragEffector].IsAlive() &&
                            _markers[_dragEffector].Get<WidgetInteractableComponent>().IsPressed &&
                            Input.IsMouseButtonDown(MouseButton.Left);

        if (!stillPressed || _dragEffector >= _effectors.Count)
        {
            _dragEffector = -1;
            _uiDirty = true;
            return;
        }

        if (TryMouseRay(out var rayOrigin, out var rayDir) && IntersectPlane(rayOrigin, rayDir, _dragPlanePoint, _dragPlaneNormal, out var planeHit))
        {
            var frame = PoseAuthoring.GetRigFrame(_preview);
            _effectors[_dragEffector].Local = frame.ToLocal(planeHit + _dragOffset);
            _uiDirty = true;
        }
    }

    private static bool TryProject(Vector3D<double> world, Vector2 viewport, out Vector2 screen)
    {
        screen = default;
        if (viewport.X <= 0 || viewport.Y <= 0) return false;

        Vector4 clip = Vector4.Transform(new Vector4(world.ToFloat(), 1f), RenderFrameContext.ViewProjectionMatrix);
        if (clip.W <= 1e-4f || !float.IsFinite(clip.W)) return false;

        float x = clip.X / clip.W, y = clip.Y / clip.W;
        if (MathF.Abs(x) > 1.2f || MathF.Abs(y) > 1.2f) return false;

        // Vulkan clip space (projection Y already flipped): y = -1 is the top of the framebuffer.
        screen = new Vector2((x + 1f) * 0.5f * viewport.X, (y + 1f) * 0.5f * viewport.Y);
        return true;
    }

    private static bool TryMouseRay(out Vector3D<double> origin, out Vector3 direction)
    {
        origin = default;
        direction = default;

        var size = Input.FramebufferSize;
        if (size.X <= 0 || size.Y <= 0 || !Matrix4x4.Invert(RenderFrameContext.ViewProjectionMatrix, out var inverse))
            return false;

        float x = 2f * Input.MousePosition.X / size.X - 1f;
        float y = 2f * Input.MousePosition.Y / size.Y - 1f;

        // Reversed Z (CameraSystem): depth 1 is the near plane, 0 the far plane.
        Vector4 near = Vector4.Transform(new Vector4(x, y, 1f, 1f), inverse);
        Vector4 far = Vector4.Transform(new Vector4(x, y, 0f, 1f), inverse);
        if (MathF.Abs(near.W) < 1e-9f || MathF.Abs(far.W) < 1e-9f) return false;

        Vector3 n = new Vector3(near.X, near.Y, near.Z) / near.W;
        Vector3 f = new Vector3(far.X, far.Y, far.Z) / far.W;
        Vector3 d = f - n;
        if (d.LengthSquared() < 1e-12f || !float.IsFinite(d.X)) return false;

        origin = n.ToDouble();
        direction = Vector3.Normalize(d);
        return true;
    }

    private static bool IntersectPlane(Vector3D<double> origin, Vector3 dir, Vector3D<double> planePoint, Vector3 normal, out Vector3D<double> hit)
    {
        hit = planePoint;
        float denom = Vector3.Dot(normal, dir);
        if (MathF.Abs(denom) < 1e-5f) return false;

        double t = Vector3D.Dot(planePoint - origin, normal.ToDouble()) / denom;
        if (t < 0) return false;

        hit = origin + dir.ToDouble() * t;
        return true;
    }

    // =====================================================================================================
    // Panel
    // =====================================================================================================

    private void RefreshPoseList()
    {
        _shownPoseRevision = _poses.Revision;
        string? current = _poseIndex >= 0 && _poseIndex < _poseIds.Count ? _poseIds[_poseIndex] : null;

        _poseIds.Clear();
        _poseIds.AddRange(_poses.EnumerateIds().Where(id => !id.StartsWith("__", StringComparison.Ordinal)).OrderBy(id => id, StringComparer.OrdinalIgnoreCase));

        // After a save, select the pose that was just written.
        string? latest = _statusText.StartsWith("Saved '", StringComparison.Ordinal) ? _statusText.Split('\'')[1] : current;
        _poseIndex = latest != null ? _poseIds.IndexOf(latest) : -1;
        if (_poseIndex < 0 && _poseIds.Count > 0) _poseIndex = 0;
        _uiDirty = true;
    }

    private void RefreshUi()
    {
        _uiDirty = false;

        SetText(_status, _statusText);
        SetText(_protoLabel, (_previewPrototype.Length > 0 ? _previewPrototype : "(none)") + DropdownArrow(_protoDrop));
        SetText(_boneLabel, (_boneNames.Count > 0 ? _boneNames[Math.Clamp(_boneIndex, 0, _boneNames.Count - 1)] : "(no skeleton yet)") + DropdownArrow(_boneDrop));
        SetText(_weaponLabel, (_weaponId.Length > 0 ? _weaponId : NoWeapon) + DropdownArrow(_weaponDrop));
        SetText(_hopsLabel, $"{_hops} hops");
        SetText(_rotationButton, SelectedUsesRotation ? "Rotation on" : "Rotation off");
        SetText(_gizmoSpaceButton, Gizmo.Local ? "Local" : "World");
        SetText(_poseLabel, PoseButtonText());
        RefreshOverrideUi();

        if (HasSelection())
        {
            var e = _effectors[_selected];
            var euler = EulerDegrees(e.Rotation);
            string rot = e.UseRotation ? $"\nrot [{euler.X:0} {euler.Y:0} {euler.Z:0}] deg" : "\nrot: bone's own (position only)";
            SetText(_selectedLabel, $"{e.Bone}  [{e.Local.X:0.00}, {e.Local.Y:0.00}, {e.Local.Z:0.00}] m{(e.Enabled ? "" : "  (off)")}{rot}  gizmo {(Gizmo.Local ? "local" : "world")}");
        }
        else if (HasOverrideSelection())
        {
            var o = _overrides[_selectedOverride];
            var euler = EulerDegrees(o.Rotation ?? Quaternion.Identity);
            SetText(_selectedLabel, $"override {o.Bone}\nlocal rot [{euler.X:0} {euler.Y:0} {euler.Z:0}] deg  (gizmo rings turn it)");
        }
        else
        {
            SetText(_selectedLabel, "No effector or override selected.");
        }

        // Effector rows (pooled; hidden when unused).
        while (_rows.Count < _effectors.Count && _effectorList.IsAlive())
        {
            Entity row = Proto.SpawnWidget("AnimEditorEffectorRow", parent: _effectorList);
            if (row == Entity.Null) break;
            _rows.Add(row);
        }

        for (int i = 0; i < _rows.Count; i++)
        {
            Entity row = _rows[i];
            if (!row.IsAlive()) continue;

            bool used = i < _effectors.Count;
            row.Get<WidgetComponent>().Visible = used;
            if (!used) continue;

            var e = _effectors[i];
            ref var listRow = ref row.Get<ListRowComponent>();
            listRow.Index = i;
            listRow.Key = e.Bone;
            listRow.Selected = i == _selected;

            ref var colors = ref row.Get<WidgetStateColorsComponent>();
            colors.Normal = listRow.Selected ? RowSelected : RowNormal;

            SetText(Proto.FindWidget(row, "BoneCell"), (e.Enabled ? "" : "(off) ") + e.Bone);
            SetText(Proto.FindWidget(row, "ChainCell"), e.SourceBone.Length > 0 ? $"from {e.SourceBone}" : $"{e.ParentHops} hops");
        }
    }

    // =====================================================================================================
    // Selected effector's property table
    // =====================================================================================================

    private const float PositionStep = 0.01f;

    /// <summary>
    /// Rows for the selected effector: on/off, rig-frame position, whether it drives the bone's rotation and that
    /// rotation (pitch, yaw, roll), and its chain (parent hops or a named source bone). Rebuilt every frame from the
    /// selection; the closures read and write the effector directly.
    /// </summary>
    private void BuildProps()
    {
        _props.Clear();
        // Pose-wide: the baked finger pose of each hand (open palm, closed fist, any Hand_ pose, or the pose's own fingers).
        _props.Add(new PropertyTable.Row("Left hand", () => HandLabel(_handL), d => SetHandShape(true, StepHand(_handL, d)),
            SetText: t => TrySetHand(true, t)));
        _props.Add(new PropertyTable.Row("Right hand", () => HandLabel(_handR), d => SetHandShape(false, StepHand(_handR, d)),
            SetText: t => TrySetHand(false, t)));
        if (HasOverrideSelection()) { BuildOverrideProps(); _propIndex = Math.Clamp(_propIndex, 0, Math.Max(0, _props.Count - 1)); return; }
        if (!HasSelection()) return;
        var e = _effectors[_selected];
        _props.Add(new PropertyTable.Row("Bone", () => e.Bone, _ => { }, SetText: t => false));
        _props.Add(new PropertyTable.Row("Enabled", () => e.Enabled ? "yes" : "no", _ => { e.Enabled = !e.Enabled; _chainsDirty = true; }));
        foreach (var (axis, unit) in new[] { ("X", Vector3.UnitX), ("Y", Vector3.UnitY), ("Z", Vector3.UnitZ) })
        {
            _props.Add(new PropertyTable.Row($"Position {axis}", () => $"{Vector3.Dot(e.Local, unit):0.000} m",
                d => e.Local += unit * (d * PositionStep),
                v => e.Local += unit * (v - Vector3.Dot(e.Local, unit))));
        }
        _props.Add(new PropertyTable.Row("Drive rotation", () => e.UseRotation ? "yes" : "no", _ =>
        {
            if (!e.UseRotation && _rigReady) e.Rotation = BoneRigRotation(e.Bone, PoseAuthoring.GetRigFrame(_preview));
            e.UseRotation = !e.UseRotation;
            _chainsDirty = true;
        }));
        foreach (var (axis, unit) in new[] { ("pitch", Vector3.UnitX), ("yaw", Vector3.UnitY), ("roll", Vector3.UnitZ) })
        {
            _props.Add(new PropertyTable.Row($"Rotation {axis}", () => $"{Vector3.Dot(EulerDegrees(e.Rotation), unit):0.#} deg",
                d => SetEuler(e, unit, Vector3.Dot(EulerDegrees(e.Rotation), unit) + d * 5f),
                v => SetEuler(e, unit, v)));
        }
        _props.Add(new PropertyTable.Row("Chain hops", () => e.SourceBone.Length > 0 ? "(source bone)" : e.ParentHops.ToString(),
            d => { e.SourceBone = string.Empty; e.ParentHops = Math.Clamp(e.ParentHops + d, 1, 16); _chainsDirty = true; },
            v => { e.SourceBone = string.Empty; e.ParentHops = Math.Clamp((int)MathF.Round(v), 1, 16); _chainsDirty = true; }));
        _props.Add(new PropertyTable.Row("Source bone", () => e.SourceBone.Length > 0 ? e.SourceBone : "(hops)",
            d =>
            {
                // Steps up or down the effector's ancestors.
                var chain = Ancestors(e.Bone);
                if (chain.Count == 0) return;
                int i = chain.IndexOf(e.SourceBone);
                i = Math.Clamp(i < 0 ? (d > 0 ? 0 : -1) : i + d, -1, chain.Count - 1);
                e.SourceBone = i < 0 ? string.Empty : chain[i];
                _chainsDirty = true;
            },
            SetText: t =>
            {
                if (!_boneLookup.ContainsKey(t)) return false;
                e.SourceBone = t;
                _chainsDirty = true;
                return true;
            }));
        _props.Add(new PropertyTable.Row("Hold source", () => e.SourceBone.Length == 0 ? "(needs a source bone)" : e.HoldSource ? "yes (only the bones below it turn)" : "no (it turns too)",
            _ => { e.HoldSource = !e.HoldSource; _chainsDirty = true; }));
        BuildPoleProps(e);
        _propIndex = Math.Clamp(_propIndex, 0, Math.Max(0, _props.Count - 1));
    }

    /// <summary>Sets one Euler angle (degrees) of an effector's rotation and switches its rotation on.</summary>
    private void SetEuler(Effector e, Vector3 axis, float degrees)
    {
        if (!e.UseRotation && _rigReady) e.Rotation = BoneRigRotation(e.Bone, PoseAuthoring.GetRigFrame(_preview));
        var euler = EulerDegrees(e.Rotation);
        euler += axis * (degrees - Vector3.Dot(euler, axis));
        euler *= MathF.PI / 180f;
        e.Rotation = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(euler.Y, euler.X, euler.Z));
        if (!e.UseRotation) { e.UseRotation = true; _chainsDirty = true; }
    }

    /// <summary>Names of a bone's ancestors, nearest first.</summary>
    private List<string> Ancestors(string bone)
    {
        var list = new List<string>();
        if (!_boneLookup.TryGetValue(bone, out var b)) return list;
        while (SkeletonHierarchy.TryGetParent(b, out var parent) && parent != _preview && list.Count < 32)
        {
            if (!parent.Has<BoneComponent>()) break;
            list.Add(parent.Get<BoneComponent>().BoneName ?? string.Empty);
            b = parent;
        }
        return list;
    }

    /// <summary>Pitch (X), yaw (Y), roll (Z) in degrees, for display.</summary>
    private static Vector3 EulerDegrees(Quaternion q)
    {
        q = Quaternion.Normalize(q);
        float sinp = 2f * (q.W * q.X - q.Y * q.Z);
        float pitch = MathF.Abs(sinp) >= 1f ? MathF.CopySign(MathF.PI / 2f, sinp) : MathF.Asin(sinp);
        float yaw = MathF.Atan2(2f * (q.W * q.Y + q.X * q.Z), 1f - 2f * (q.X * q.X + q.Y * q.Y));
        float roll = MathF.Atan2(2f * (q.W * q.Z + q.X * q.Y), 1f - 2f * (q.X * q.X + q.Z * q.Z));
        return new Vector3(pitch, yaw, roll) * (180f / MathF.PI);
    }

    private void SetStatus(string text)
    {
        _statusText = text;
        _uiDirty = true;
        LogInfo(text);
    }

    private static string GetText(Entity widget) =>
        widget.IsAlive() && widget.Has<WidgetTextComponent>() ? widget.Get<WidgetTextComponent>().Text ?? string.Empty : string.Empty;

    private static void SetText(Entity widget, string text)
    {
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>())
            widget.Get<WidgetTextComponent>().Text = text;
    }
}
