using Asswipe.Shared.Editor;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Models;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.YAML;
using Asswipe.Systems.Physics;
using BepuPhysics;
using Silk.NET.Input;
using Silk.NET.Maths;
using Asswipe.Client.Graphics.Overlay;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Drives the "ColliderEditor" screen (Editor Selector > Collider Editor).
///
/// <para>Loads any entity prototype with a model, static or skeletal, into an isolated preview. The list of them can be
/// narrowed (<see cref="MeshEntityFilter"/>) and searched. It edits one of three things (<see cref="Editing"/>): the colliders
/// on bones, a list of shapes in the entity's frame (ColliderEditorSystem.Shapes.cs), or the entity's sockets
/// (<see cref="EntitySocketEditing"/>).</para>
///
/// <para>Bone colliders are a <see cref="RagdollProfilePrototype"/>: one collider per bone (capsule, sphere, box or cylinder) with offset, rotation, per-axis scale, hit zone, mass
/// share and joint (ball swing/twist cone, hinge axis/range, fixed or free root). Colliders and bone joints are drawn as dot
/// outlines over the 3D view; the collider under the mouse is ray-tested with the same <see cref="BoneColliderMath"/> the
/// damage code uses, so what highlights here is exactly what a bullet would hit.</para>
///
/// <para>"Auto-fit" builds a full humanoid (or generic) profile from the skeleton. "Test as ragdoll" registers the working copy
/// and runs it through <see cref="RagdollSystem"/> on the preview (limp, active, or a poke on the selected body, which
/// starts a partial chain reaction), standing on a temporary floor. Save writes
/// <c>Assets/Prototypes/Ragdolls/&lt;id&gt;.yml</c> and registers it, so rigs using that profile pick it up at once.</para>
///
/// Runs at Main / -60 like the Animation Editor.
/// </summary>
public sealed partial class ColliderEditorSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private AnimationEvaluationSystem _evaluation = default!;
    [Dependency] private RagdollSystem _ragdolls = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    public enum Editing { Bones, Shapes, Sockets }

    public const string ScreenId = "ColliderEditor";
    public const string DefaultPrototype = "PlayerEntity";
    public static readonly Vector3D<double> PreviewOrigin = new(0.0, 5200.0, 0.0);

    /// <summary>A person, for models with a skeleton: their file's bounds are of the pose they were modelled in.</summary>
    private const float SkeletonViewRadius = 0.95f;
    private static readonly string[] ModeNames = { "Bone colliders", "Collider shapes", "Sockets" };

    private static readonly Vector4 ColliderColor = new(0.25f, 0.8f, 1.0f, 0.85f);
    private static readonly Vector4 SelectedColor = new(1.0f, 0.78f, 0.25f, 1.0f);
    private static readonly Vector4 HoverColor = new(1.0f, 0.3f, 0.25f, 1.0f);
    private static readonly Vector4 LinkColor = new(0.7f, 0.7f, 0.75f, 0.6f);
    private static readonly Vector4 AxisColor = new(1.0f, 0.35f, 0.9f, 1.0f);
    private static readonly Vector4 BoneColor = new(0.85f, 0.85f, 0.9f, 0.55f);
    private static readonly Vector4 BoneSelectedColor = new(1.0f, 0.78f, 0.25f, 1.0f);
    private static readonly Vector4 BoneHasBodyColor = new(0.3f, 0.9f, 0.5f, 0.8f);

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    private EditorViewport _view = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null;
    private Entity _status, _filterLabel, _protoLabel, _profileLabel, _boneLabel, _bodyLabel, _propTable, _selectedLabel, _profileInput;
    private readonly List<Entity> _boneMarkers = new();

    private EditorDropdowns _drops = null!;
    private PropertyTable _table = null!;
    private EntitySocketEditing _sockets = null!;
    private Editing _editing;
    /// <summary>What to edit whatever the entity is, once picked. Without it the entity decides.</summary>
    private Editing? _asked;
    /// <summary>The entities with a model, and those of them that the filter leaves.</summary>
    private readonly List<string> _allProtoIds = new(), _protoIds = new();
    private int _filter;
    private bool _skeletal;
    /// <summary>The box around the model in the entity's space (m), when its file could be read.</summary>
    private (Vector3 Min, Vector3 Max)? _bounds;
    private readonly List<string> _profileIds = new();
    private RagdollProfilePrototype _working = new();
    private bool _rigReady;
    private readonly List<Entity> _bones = new();
    private readonly Dictionary<string, Entity> _boneLookup = new(StringComparer.Ordinal);
    private int _boneIndex;
    private int _selected = -1;
    private int _hovered = -1;
    private readonly List<PropertyTable.Row> _props = new();
    private int _propIndex;
    private bool _dirty;
    private string _statusText = string.Empty;
    private bool _uiDirty = true;
    private StaticHandle? _floor;
    private int _pendingPoke;
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();

    /// <summary>The profile being edited (tests and tools).</summary>
    public RagdollProfilePrototype Working => _working;
    public Entity PreviewEntity => _view?.Preview ?? Entity.Null;
    public Vector3D<double> StageOrigin => _view?.Origin ?? PreviewOrigin;
    public int SelectedBody => _selected;
    public Editing Mode => _editing;
    public EntitySocketEditing Sockets => _sockets;

    /// <summary>The viewport overlay pen (line/point stats for tests).</summary>
    public OverlayPen OverlayPen => _view.Pen;

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, PreviewOrigin, "EditorOverlayDot");
        _sockets = new EntitySocketEditing(_view, Gizmo, _boneLookup);
        _table = new PropertyTable(Proto, _interaction, "col", visibleRows: 9, nameWidth: 116f, valueWidth: 170f);
        _drops = new EditorDropdowns(Proto, _interaction, "col");
        _drops.Add("mode", "ModeLabel", () => ModeNames, () => (int)_editing, i => _leaveGuard.Switch(_dirty || _sockets.Dirty, ModeNames[i], SetStatus, _ => Edit((Editing)i)));
        _drops.Add("filter", "FilterLabel", () => MeshEntityFilter.All.Select(f => f.Name).ToList(), () => _filter, SetFilter);
        _drops.Add("proto", "ProtoLabel", () => _protoIds, () => _protoIds.IndexOf(_view.PreviewPrototype), i => _leaveGuard.Switch(_dirty || _sockets.Dirty, _protoIds[i], SetStatus, PickPrototype));
        _drops.Add("profile", "ProfileLabel", () => ProfileIds, () => ProfileIds.IndexOf(ProfileId), i => _leaveGuard.Switch(_dirty || _sockets.Dirty, ProfileIds[i], SetStatus, LoadProfileOrSet));
        _drops.Add("bone", "BoneLabel", BoneNames, () => _boneIndex, i => SelectBone(i));
        _drops.Add("body", "BodyLabel", ListNames, ListIndex, SelectListed);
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

        if (_skeletal && _editing != Editing.Shapes && SkeletonHierarchy.IsAlive(_view.Preview) && !_rigReady) TryInitializeRig();

        switch (_editing)
        {
            case Editing.Shapes: UpdateShapes(); break;
            case Editing.Sockets: UpdateSockets(); break;
            default:
                _view.UpdateCamera();
                if (_rigReady)
                {
                    UpdateHover();
                    UpdatePoke();
                }
                DrawOverlay();
                break;
        }

        Edits.Update(busy: Gizmo.Dragging);
        _drops.Sync();
        if (_uiDirty) RefreshUi();
        _table.Sync(_propTable, _props, _propIndex);
    }

    // =====================================================================================================
    // Attach / detach / loading
    // =====================================================================================================

    private void Attach(Entity root)
    {
        _root = _view.Screen = root;
        _overlay = Proto.FindWidget(root, "Overlay");
        _status = Proto.FindWidget(root, "StatusLabel");
        _filterLabel = Proto.FindWidget(root, "FilterLabel");
        _protoLabel = Proto.FindWidget(root, "ProtoLabel");
        _profileLabel = Proto.FindWidget(root, "ProfileLabel");
        _boneLabel = Proto.FindWidget(root, "BoneLabel");
        _bodyLabel = Proto.FindWidget(root, "BodyLabel");
        _propTable = Proto.FindWidget(root, "PropTable");
        _selectedLabel = Proto.FindWidget(root, "SelectedLabel");
        _profileInput = Proto.FindWidget(root, "ProfileIdInput");
        _modeLabel = Proto.FindWidget(root, "ModeLabel");
        _spaceButton = Proto.FindWidget(root, "GizmoSpaceButton");
        _addButton = Proto.FindWidget(root, "AddBodyButton");
        _boneMarkers.Clear();
        _drops.Attach(root);

        _allProtoIds.Clear();
        _allProtoIds.AddRange(_view.MeshPrototypeIds());
        SetFilter(_filter);
        _view.PlaceStage(PreviewOrigin);
        _view.EnsureCamera();

        string initial = _view.PreviewPrototype.Length > 0 && _allProtoIds.Contains(_view.PreviewPrototype) ? _view.PreviewPrototype
            : _allProtoIds.Contains(DefaultPrototype) ? DefaultPrototype
            : _allProtoIds.FirstOrDefault() ?? string.Empty;

        if (initial.Length > 0) LoadPrototype(initial);
        else SetStatus("No entity prototype with a LoadMesh component is loaded.");
        _uiDirty = true;
    }

    private void Detach()
    {
        StopSimulation();
        _drops.Detach();
        _table.Detach();
        _view.Close();
        _root = _overlay = _status = _filterLabel = _protoLabel = _profileLabel = _boneLabel = _bodyLabel = _propTable = _selectedLabel = _profileInput = Entity.Null;
        _boneMarkers.Clear();
        _rigReady = false;
        _editing = Editing.Bones;
        _asked = null;
        _modeLabel = _spaceButton = _addButton = Entity.Null;
    }

    private void SetFilter(int index)
    {
        _filter = index;
        var fits = MeshEntityFilter.All[index].Fits;
        _protoIds.Clear();
        _protoIds.AddRange(_allProtoIds.Where(id => Proto.TryGetEntityPrototype(id) is { } p && fits(p)));
        _uiDirty = true;
    }

    private void PickPrototype(string id)
    {
        // Going through entities to place their sockets shouldn't mean asking for sockets each time.
        if (_editing != Editing.Sockets) _asked = null;
        LoadPrototype(id);
    }

    /// <summary>Edits the bones' colliders, the shapes or the sockets of the entity.</summary>
    public void Edit(Editing what)
    {
        _asked = what;
        if (_view.PreviewPrototype.Length > 0) LoadPrototype(_view.PreviewPrototype);
    }

    private void LoadPrototype(string id)
    {
        StopSimulation();
        bool another = id != _view.PreviewPrototype;
        if (!_view.LoadPreview(id, out string error)) { SetStatus(error); return; }
        _rigReady = false;
        _bones.Clear();
        _boneLookup.Clear();
        _boneIndex = 0;
        _selected = _hovered = -1;

        var prototype = Proto.TryGetEntityPrototype(id);
        _skeletal = prototype != null && MeshEntityFilter.IsSkeletal(prototype);
        // Before anything has run on it: loading the model takes the component off, and a machine's sockets get the model's mixed in.
        _sockets.Load(_view.Preview, _skeletal);
        Edits.Reset();
        Measure(another);
        HoldStill();

        string? set = _view.PrototypeComponentField(id, ColliderSetAuthoring.ComponentName, "set");
        _editing = _asked ?? (set != null || !_skeletal ? Editing.Shapes : Editing.Bones);
        switch (_editing)
        {
            case Editing.Shapes:
                RefreshSetList(set ?? id + "Colliders");
                LoadSet(set ?? id + "Colliders");
                break;
            case Editing.Sockets:
                RebuildProps();
                SetStatus($"'{id}' has {_sockets.All.Count} sockets.");
                break;
            default:
                // The prototype's own profile (Ragdoll component), else "<Prototype>Ragdoll".
                string profileId = _view.PrototypeRagdollProfile(id) ?? id + "Ragdoll";
                RefreshProfileList(profileId);
                LoadProfile(profileId);
                SetStatus(_skeletal ? $"Loading '{id}'..." : $"'{id}' is a static model and has no bones: edit its shapes instead.");
                break;
        }
    }

    /// <summary>Finds the model's size, and shows all of a model that has another than the last one.</summary>
    private void Measure(bool frame)
    {
        _bounds = null;
        if (!_view.Preview.Has<LoadMeshComponent>()) return;
        var model = _view.Preview.Get<LoadMeshComponent>();
        if (string.IsNullOrEmpty(model.MeshPath) || ModelFile.Bounds(model.MeshPath) is not { } box) return;
        var scale = _view.Preview.Get<TransformComponent>().Scale;
        Vector3 a = (box.Min + model.Offset) * scale, b = (box.Max + model.Offset) * scale;
        _bounds = (Vector3.Min(a, b), Vector3.Max(a, b));
        if (frame && !_skeletal) _view.Frame((a + b) * 0.5f, Vector3.Distance(a, b) * 0.5f);
        else if (frame) _view.Frame(Vector3.UnitY, SkeletonViewRadius);
    }

    /// <summary>The preview neither falls nor collides: it would leave the stage, and its saved shapes would get in the way of the ones being edited.</summary>
    private void HoldStill()
    {
        var preview = _view.Preview;
        if (preview.Has<RigidBodyComponent>()) RemoveComponent<RigidBodyComponent>(preview);
        if (preview.Has<ColliderSetComponent>()) RemoveComponent<ColliderSetComponent>(preview);
    }

    private void RefreshProfileList(string? include)
    {
        _profileIds.Clear();
        _profileIds.AddRange(Proto.EnumeratePrototypes<RagdollProfilePrototype>().Select(p => p.ID));
        if (include != null && !_profileIds.Contains(include)) _profileIds.Add(include);
        _profileIds.Sort(StringComparer.OrdinalIgnoreCase);
    }

    private void LoadProfile(string id)
    {
        var saved = Proto.TryIndex<RagdollProfilePrototype>(id);
        _working = saved != null ? RagdollAuthoring.Clone(saved) : new RagdollProfilePrototype { ID = id, Skeleton = _view.PreviewPrototype };
        _selected = _working.Bodies.Count > 0 ? 0 : -1;
        _dirty = false;
        Edits.Reset();
        SetText(_profileInput, id);
        RebuildProps();
        SetStatus(saved != null ? $"Profile '{id}': {_working.Bodies.Count} bodies." : $"'{id}' is new: press Auto-fit to build colliders from the skeleton.");
    }

    private void TryInitializeRig()
    {
        if (_evaluation.GetRestPose(_view.Preview) == null) return;
        SkeletonHierarchy.BuildBoneNameMap(_view.Preview, _boneLookup);
        _bones.Clear();
        SkeletonHierarchy.CollectSubtree(_view.Preview, _bones, includeRoot: false, bonesOnly: true);
        _rigReady = true;
        if (_editing == Editing.Sockets)
        {
            RebuildProps();
            return;
        }
        if (_selected >= 0) SelectBody(_selected);
        int missing = _working.Bodies.Count(b => !_boneLookup.ContainsKey(b.Bone));
        SetStatus($"{_view.PreviewPrototype}: {_bones.Count} bones, profile '{_working.ID}' has {_working.Bodies.Count} bodies" + (missing > 0 ? $" ({missing} on missing bones)" : "") + ".");
    }

    // =====================================================================================================
    // Actions
    // =====================================================================================================

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("col:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    private readonly UnsavedGuard _leaveGuard = new();

    private EditorUndo? _edits;
    /// <summary>What Ctrl+Z takes back.</summary>
    public EditorUndo Edits => _edits ??= new EditorUndo(() => [_working, _set, _sockets.State.Written], PutBack, SetStatus);

    private void PutBack(object?[] was)
    {
        (_working, _set) = ((RagdollProfilePrototype)was[0]!, (ColliderSetPrototype)was[1]!);
        var sockets = (List<EditedSocket>)was[2]!;
        if (!StateCopy.Same(_sockets.State.Written, sockets))
            _sockets.State = (sockets, new HashSet<EntitySocketKind>());
        if (!Edits.PartChanged(2)) _sockets.ClearDirty();
        _dirty = Edits.PartChanged(0) || Edits.PartChanged(1);
        if (_editing == Editing.Shapes) SelectShape(Math.Min(_shape, _set.Colliders.Count - 1));
        else if (_editing == Editing.Bones) SelectBody(Math.Min(_selected, _working.Bodies.Count - 1));
        RebuildProps();
        _uiDirty = true;
    }

    [Event]
    public void OnLeaving(ref UiScreenLeavingEvent ev)
    {
        if (ev.Cancelled || ev.From != ScreenId || !_leaveGuard.Holds(_dirty || _sockets.Dirty)) return;
        ev.Cancelled = true;
        SetStatus(UnsavedGuard.Message);
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith("col:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    /// <summary>Runs an editor action by name (buttons, console and tests use the same path).</summary>
    public void Handle(string action, Entity widget = default, string text = "")
    {
        _uiDirty = true;
        if (_drops.TryHandle(action, widget, text)) return;
        if (_table.TryHandle(action, widget, text, _props, out int row, out bool changed))
        {
            _propIndex = row;
            if (!changed) return;
            if (_editing != Editing.Sockets) _dirty = true;
            RebuildProps(); // shape and joint kinds change which rows there are
            return;
        }
        if (action == "col:gizmo-space") { Gizmo.Local = !Gizmo.Local; return; }
        if (HandleShapes(action, text) || HandleSockets(action)) return;
        switch (action)
        {
            case "col:autofit":
                AutoFit();
                break;

            case "col:revert":
                LoadProfile(_working.ID);
                break;

            case "col:bone-pick":
                if (widget.IsAlive() && widget.Has<ListRowComponent>())
                {
                    SelectBone(Math.Clamp(widget.Get<ListRowComponent>().Index, 0, Math.Max(0, _bones.Count - 1)));
                }
                break;

            case "col:body-add":
                AddOrRefitBody(BoneName(_boneIndex));
                break;

            case "col:body-remove":
                if (_selected < 0 || _selected >= _working.Bodies.Count) break;
                SetStatus($"Removed the collider on '{_working.Bodies[_selected].Bone}'.");
                _working.Bodies.RemoveAt(_selected);
                SelectBody(Math.Min(_selected, _working.Bodies.Count - 1));
                _dirty = true;
                break;

            case "col:sim-limp":
            case "col:sim-active":
                StartSimulation(action == "col:sim-active" ? RagdollMode.Active : RagdollMode.Limp);
                break;

            case "col:sim-poke":
                Poke();
                break;

            case "col:sim-reset":
                StopSimulation();
                SetStatus("Simulation reset.");
                break;

            case "col:save":
                Save((text.Length > 0 ? text : GetText(_profileInput)).Trim());
                break;
        }
    }

    private string BoneName(int index) =>
        index >= 0 && index < _bones.Count && _bones[index].IsAlive() ? _bones[index].Get<BoneComponent>().BoneName ?? string.Empty : string.Empty;

    private List<string> BoneNames() => Enumerable.Range(0, _bones.Count).Select(BoneName).ToList();

    private void SelectBone(int index)
    {
        _boneIndex = index;
        if (_editing == Editing.Bones) SelectBodyForBone(BoneName(index));
    }

    // The profile and body lists hold what is being edited.

    private List<string> ProfileIds => _editing == Editing.Shapes ? _setIds : _profileIds;
    private string ProfileId => _editing == Editing.Shapes ? _set.ID : _working.ID;

    private void LoadProfileOrSet(string id)
    {
        if (_editing == Editing.Shapes) LoadSet(id);
        else LoadProfile(id);
    }

    private List<string> ListNames() => _editing switch
    {
        Editing.Shapes => _set.Colliders.Select((c, i) => $"{i + 1}  {c.Shape}").ToList(),
        Editing.Sockets => _sockets.All.Select(EntitySocketEditing.Label).ToList(),
        _ => _working.Bodies.Select(b => $"{b.Bone}  {b.Shape}").ToList()
    };

    private int ListIndex() => _editing switch { Editing.Shapes => _shape, Editing.Sockets => _sockets.SelectedIndex, _ => _selected };

    private void SelectListed(int index)
    {
        switch (_editing)
        {
            case Editing.Shapes: SelectShape(index); break;
            case Editing.Sockets: _sockets.Select(index); RebuildProps(); break;
            default: SelectBody(index); break;
        }
    }

    private void SelectBodyForBone(string bone)
    {
        int body = _working.Bodies.FindIndex(b => b.Bone == bone);
        if (body >= 0) SelectBody(body);
        else
        {
            _selected = -1;
            RebuildProps();
        }
    }

    private void SelectBody(int index)
    {
        _selected = index >= 0 && index < _working.Bodies.Count ? index : -1;
        if (_selected >= 0)
        {
            int bone = _bones.FindIndex(b => b.IsAlive() && b.Get<BoneComponent>().BoneName == _working.Bodies[_selected].Bone);
            if (bone >= 0) _boneIndex = bone;
        }
        RebuildProps();
        _uiDirty = true;
    }

    private void AutoFit()
    {
        if (!_rigReady) { SetStatus("The preview skeleton is not ready yet."); return; }
        var fitted = RagdollAuthoring.AutoFit(_view.Preview, _working.ID, _view.PreviewPrototype, _working.TotalMass > 0f ? _working.TotalMass : 75f);
        _working.Bodies = fitted.Bodies;
        _working.Skeleton = _view.PreviewPrototype;
        SelectBody(_working.Bodies.Count > 0 ? 0 : -1);
        _dirty = true;
        SetStatus($"Auto-fit {_working.Bodies.Count} bodies on {_view.PreviewPrototype}. Review limits, then Save.");
    }

    private void AddOrRefitBody(string bone)
    {
        if (!_rigReady || bone.Length == 0 || !_boneLookup.TryGetValue(bone, out var boneEntity)) { SetStatus("Pick a bone first."); return; }

        var fitted = RagdollAuthoring.AutoFit(_view.Preview, _working.ID, _view.PreviewPrototype).Find(bone);
        if (fitted == null)
        {
            // Not a bone the humanoid auto-fit knows (finger, tail, prop): a thin capsule towards its farthest child.
            var world = SkeletonHierarchy.ComputeWorldMatrix(boneEntity);
            Quaternion rot = BoneColliderMath.ExtractRotation(world);
            Vector3 dir = Vector3.UnitY;
            float length = 0.08f;
            foreach (var child in _bones)
            {
                if (!SkeletonHierarchy.TryGetParent(child, out var p) || p != boneEntity) continue;
                var delta = (SkeletonHierarchy.ComputeWorldMatrix(child).GetTranslation() - world.GetTranslation()).ToFloat();
                if (delta.Length() > length) { length = delta.Length(); dir = Vector3.Normalize(Vector3.Transform(delta, Quaternion.Inverse(rot))); }
            }
            float radius = MathF.Max(0.015f, length * 0.18f);
            fitted = new BoneColliderDefinition
            {
                Bone = bone,
                Shape = ColliderShapeKind.Capsule,
                Radius = radius,
                Length = MathF.Max(0.01f, length - radius),
                Offset = dir * (length * 0.5f),
                Rotation = global::QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, dir),
                MassFraction = 0.01f,
                Zone = HitZone.Appendage
            };
        }

        int existing = _working.Bodies.FindIndex(b => b.Bone == bone);
        if (existing >= 0) _working.Bodies[existing] = fitted;
        else _working.Bodies.Add(fitted);
        SelectBody(existing >= 0 ? existing : _working.Bodies.Count - 1);
        _dirty = true;
        SetStatus(existing >= 0 ? $"Refitted '{bone}'." : $"Added a {fitted.Shape} on '{bone}'.");
    }

    private void Save(string id)
    {
        if (!PrototypeFileWriter.IsValidId(id)) { SetStatus("Profile ids may use letters, digits, '_', '-' and '.'."); return; }
        _working.ID = id;
        if (!_working.Skeleton.IsValid) _working.Skeleton = _view.PreviewPrototype;
        try
        {
            string path = RagdollAuthoring.Save(_working);
            Proto.RegisterDataPrototype(RagdollAuthoring.Clone(_working));
            RefreshProfileList(id);
            _dirty = false;
            Edits.SavedPart(0);
            SetText(_profileInput, id);
            SetStatus($"Saved '{id}' ({_working.Bodies.Count} bodies) to {path}");
        }
        catch (Exception ex)
        {
            LogError($"Saving ragdoll profile '{id}' failed: {ex.Message}");
            SetStatus($"Save failed: {ex.Message}");
        }
    }

    // =====================================================================================================
    // Properties of the selected body
    // =====================================================================================================

    /// <summary>No side of a shape is thinner than this (m).</summary>
    private const float MinSize = 0.005f, MinScale = 0.05f;

    private static string M(float v) => $"{v:0.000} m";
    private static string D(float v) => $"{v:0.#} deg";

    private void RebuildProps()
    {
        _props.Clear();
        switch (_editing)
        {
            case Editing.Shapes: AddSetProps(); break;
            case Editing.Sockets: _sockets.AddRows(_props); break;
            default: AddBodyProps(); break;
        }
        _propIndex = Math.Clamp(_propIndex, 0, Math.Max(0, _props.Count - 1));
        _uiDirty = true;
    }

    private void AddBodyProps()
    {
        if (_selected >= 0 && _selected < _working.Bodies.Count)
        {
            var b = _working.Bodies[_selected];
            var j = b.Joint;
            AddShapeProps(b, includeZone: true);
            Number("Mass share", () => $"{b.MassFraction:0.000}", v => b.MassFraction = MathF.Max(0f, v));
            _props.Add(PropertyTable.Row.Of("Joint", () => j.Kind, v => j.Kind = v));
            switch (j.Kind)
            {
                case RagdollJointKind.Ball:
                    Number("Swing limit", () => D(j.SwingLimitDegrees), v => j.SwingLimitDegrees = Math.Clamp(v, 1f, 179f));
                    Number("Twist min", () => D(j.TwistMinDegrees), v => j.TwistMinDegrees = Math.Clamp(v, -179f, j.TwistMaxDegrees));
                    Number("Twist max", () => D(j.TwistMaxDegrees), v => j.TwistMaxDegrees = Math.Clamp(v, j.TwistMinDegrees, 179f));
                    break;
                case RagdollJointKind.Hinge:
                    _props.Add(PropertyTable.Row.Of("Hinge axis", () => FormatAxis(j.HingeAxis), () => Axes.Select(FormatAxis).ToList(),
                        name => j.HingeAxis = Axes.First(a => FormatAxis(a) == name)));
                    Number("Hinge min", () => D(j.HingeMinDegrees), v => j.HingeMinDegrees = Math.Clamp(v, -179f, j.HingeMaxDegrees));
                    Number("Hinge max", () => D(j.HingeMaxDegrees), v => j.HingeMaxDegrees = Math.Clamp(v, j.HingeMinDegrees, 179f));
                    break;
            }
            if (j.Kind is RagdollJointKind.Ball or RagdollJointKind.Hinge)
                Number("Muscle strength", () => $"{j.Strength:0.00}", v => j.Strength = MathF.Max(0f, v));
        }

        Number("Total mass", () => $"{_working.TotalMass:0.0} kg", v => _working.TotalMass = MathF.Max(1f, v));
        Number("Friction", () => $"{_working.Friction:0.00}", v => _working.Friction = Math.Clamp(v, 0f, 2f));
    }

    private void Number(string name, Func<string> show, Action<float> set) => _props.Add(new PropertyTable.Row(name, show, set));

    /// <summary>Shape, size, offset, rotation and scale properties shared by bone colliders and entity shapes.</summary>
    private void AddShapeProps(BoneColliderDefinition b, bool includeZone)
    {
        _props.Add(PropertyTable.Row.Of("Shape", () => b.Shape, v => b.Shape = v));
        if (includeZone) _props.Add(PropertyTable.Row.Of("Hit zone", () => b.Zone, v => b.Zone = v));
        if (b.Shape == ColliderShapeKind.Box) PerAxis("Size", axis => M(b.Size[axis]), (axis, v) => b.Size[axis] = MathF.Max(MinSize, v));
        else
        {
            Number("Radius", () => M(b.Radius), v => b.Radius = MathF.Max(MinSize, v));
            if (b.Shape != ColliderShapeKind.Sphere) Number("Length", () => M(b.Length), v => b.Length = MathF.Max(0f, v));
        }
        PerAxis("Offset", axis => M(b.Offset[axis]), (axis, v) => b.Offset[axis] = v);
        foreach (var (name, axis) in new[] { ("pitch", 0), ("yaw", 1), ("roll", 2) })
            Number("Rotation " + name, () => D(EditorAngles.Of(b.Rotation)[axis]), v => b.Rotation = EditorAngles.With(b.Rotation, axis, v));
        PerAxis("Scale", axis => $"{b.Scale[axis]:0.00}", (axis, v) => b.Scale[axis] = MathF.Max(MinScale, v));
    }

    private void PerAxis(string name, Func<int, string> show, Action<int, float> set)
    {
        for (int i = 0; i < 3; i++)
        {
            int axis = i;
            Number($"{name} {"XYZ"[axis]}", () => show(axis), v => set(axis, v));
        }
    }

    private static readonly Vector3[] Axes = { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };

    private static string FormatAxis(Vector3 a) =>
        Math.Abs(a.X) > 0.9f ? (a.X > 0 ? "+X" : "-X") : Math.Abs(a.Y) > 0.9f ? (a.Y > 0 ? "+Y" : "-Y") : Math.Abs(a.Z) > 0.9f ? (a.Z > 0 ? "+Z" : "-Z") : $"[{a.X:0.0} {a.Y:0.0} {a.Z:0.0}]";

    // =====================================================================================================
    // Sockets
    // =====================================================================================================

    private bool HandleSockets(string action)
    {
        if (_editing != Editing.Sockets) return false;
        switch (action)
        {
            case "col:body-add":
                // On the front of the model, where a panel can be got at.
                var front = _bounds is { } box ? new Vector3((box.Min.X + box.Max.X) * 0.5f, (box.Min.Y + box.Max.Y) * 0.5f, box.Max.Z) : Vector3.Zero;
                var added = _sockets.Add(_rigReady ? BoneName(_boneIndex) : string.Empty, front / _view.Preview.Get<TransformComponent>().Scale);
                RebuildProps();
                SetStatus(added.Kind == EntitySocketKind.Panel ? "Added a panel socket: drag it into place. Machines use these."
                    : $"Added an armor socket on '{added.Bone}': drag it into place.");
                return true;
            case "col:body-remove":
                bool removed = _sockets.Remove();
                RebuildProps();
                SetStatus(removed ? "Removed the socket. If the model has one of that name, that one counts again."
                    : _sockets.Selected != null ? "That socket is part of the model: take its empty out in Blender." : "No socket is selected.");
                return true;
            case "col:save":
                SaveSockets();
                return true;
            case "col:bone-pick":
                return false;
        }
        return true; // profiles and ragdoll tests aren't about sockets
    }

    private void SaveSockets()
    {
        if (!_sockets.Dirty) { SetStatus("No socket was changed."); return; }
        try
        {
            string path = _sockets.Save(Proto, _view.PreviewPrototype);
            Edits.SavedPart(2);
            SetStatus($"Saved the sockets of '{_view.PreviewPrototype}' to {path}");
        }
        catch (Exception ex)
        {
            LogError($"Saving the sockets of '{_view.PreviewPrototype}' failed: {ex.Message}");
            SetStatus($"Save failed: {ex.Message}");
        }
    }

    private void UpdateSockets()
    {
        _view.UpdateCamera(blockMouse: Gizmo.Dragging);
        if (_sockets.Update(EyePosition, Input.IsMouseCapturedByUi)) RebuildProps();
        if (_overlay.IsAlive())
        {
            _view.BeginDots(_overlay);
            _sockets.Draw(_overlay, EyePosition);
            _view.EndDots();
        }
        UpdateBoneMarkers();
    }

    private void RefreshSocketsUi()
    {
        bool machine = _view.Preview.IsAlive() && _view.Preview.Has<Asswipe.Shared.Components.Machines.MachineComponent>();
        SetText(_selectedLabel, _sockets.Selected switch
        {
            null => "No socket selected.",
            { FromModel: true } => "Made in the model. Changing it here writes it on the entity, which then counts instead.",
            { Kind: EntitySocketKind.Panel } when !machine => "Only machines use panel sockets, and this isn't one.",
            _ => _sockets.Dirty ? "Written on the entity. Not saved yet." : "Written on the entity."
        });
    }

    // =====================================================================================================
    // Simulation test
    // =====================================================================================================

    private void StartSimulation(RagdollMode mode)
    {
        if (!_rigReady || _working.Bodies.Count == 0) { SetStatus("Nothing to simulate: add or auto-fit colliders first."); return; }
        var preview = _view.Preview;

        _ragdolls.ExitRagdoll(preview, 0f);
        Proto.RegisterDataPrototype(RagdollAuthoring.Clone(_working));
        if (!preview.Has<RagdollComponent>()) AddComponent(preview, new RagdollComponent { Profile = _working.ID });
        preview.Get<RagdollComponent>().Profile = _working.ID;

        if (_floor == null)
        {
            _floor = _bepu.AddStaticBox(_view.Origin - new Vector3D<double>(0, 0.25, 0), new Vector3(20f, 0.5f, 20f));
        }

        bool ok = mode == RagdollMode.Active ? _ragdolls.EnterActive(preview) : _ragdolls.EnterLimp(preview);
        SetStatus(ok ? $"Simulating '{_working.ID}' ({mode}){(_dirty ? " - unsaved edits registered for this session" : "")}. Physics starts 10 s after launch."
                     : "Could not start the ragdoll.");
    }

    private void StopSimulation()
    {
        var preview = _view?.Preview ?? Entity.Null;
        if (SkeletonHierarchy.IsAlive(preview) && preview.Has<RagdollComponent>())
        {
            _ragdolls.ExitRagdoll(preview, 0f);
            RemoveComponent<RagdollComponent>(preview);
            // No InvalidateRig here: it would re-capture the fallen pose as the rest pose. The evaluator re-seeds every
            // bone from the cached rest pose next frame, which stands the preview back up.
        }
        if (_floor is { } floor) _bepu.RemoveStatic(floor);
        _floor = null;
        _pendingPoke = 0;
    }

    /// <summary>
    /// Poke the selected body from the camera direction. On an animated preview this starts a partial chain reaction
    /// (the same path a normal hit takes); the impulse lands once the chain's bodies exist (next physics step).
    /// </summary>
    private void Poke()
    {
        if (_selected < 0 || !_rigReady) { SetStatus("Select a body to poke."); return; }
        var preview = _view.Preview;
        if (!preview.Has<RagdollComponent>() || preview.Get<RagdollComponent>().Mode == RagdollMode.Animated)
        {
            Proto.RegisterDataPrototype(RagdollAuthoring.Clone(_working));
            if (!preview.Has<RagdollComponent>()) AddComponent(preview, new RagdollComponent { Profile = _working.ID });
            preview.Get<RagdollComponent>().Profile = _working.ID;
            int bodies = _ragdolls.EnterPartial(preview, _working.Bodies[_selected].Bone, 1, 0.8f);
            SetStatus($"Partial reaction on '{_working.Bodies[_selected].Bone}' ({bodies} bodies).");
        }
        _pendingPoke = 3;
    }

    private void UpdatePoke()
    {
        if (_pendingPoke <= 0 || _selected < 0 || _selected >= _working.Bodies.Count) return;
        var def = _working.Bodies[_selected];
        if (!_boneLookup.TryGetValue(def.Bone, out var bone)) { _pendingPoke = 0; return; }
        var pose = BoneColliderMath.GetWorldPose(bone.Get<TransformComponent>().WorldMatrix, def);
        _view.Basis(out Vector3 forward, out _, out _);
        float mass = MathF.Max(1f, _working.TotalMass * def.MassFraction);
        if (_ragdolls.ApplyImpulse(_view.Preview, def.Bone, forward * (mass * 3f), pose.Center)) _pendingPoke = 0;
        else _pendingPoke--;
    }

    // =====================================================================================================
    // Viewport
    // =====================================================================================================

    private ColliderPose PoseOf(BoneColliderDefinition def, out bool ok)
    {
        ok = _boneLookup.TryGetValue(def.Bone, out var bone) && SkeletonHierarchy.IsAlive(bone);
        return ok ? BoneColliderMath.GetWorldPose(bone.Get<TransformComponent>().WorldMatrix, def) : default;
    }

    private void UpdateHover()
    {
        _hovered = -1;
        if (Input.IsMouseCapturedByUi || !EditorViewport.TryMouseRay(out var origin, out var dir)) return;

        float best = float.MaxValue;
        for (int i = 0; i < _working.Bodies.Count; i++)
        {
            var pose = PoseOf(_working.Bodies[i], out bool ok);
            if (!ok) continue;
            if (BoneColliderMath.Raycast(_working.Bodies[i], pose, origin, dir, 1000f, out var hit) && hit.Distance < best)
            {
                best = hit.Distance;
                _hovered = i;
            }
        }

        if (_hovered >= 0 && Input.IsMouseButtonPressed(MouseButton.Left))
            SelectBody(_hovered);
    }

    private void DrawOverlay()
    {
        if (!_overlay.IsAlive()) return;
        _view.BeginDots(_overlay);

        if (_rigReady)
        {
            for (int i = 0; i < _working.Bodies.Count; i++)
            {
                var def = _working.Bodies[i];
                var pose = PoseOf(def, out bool ok);
                if (!ok) continue;
                bool selected = i == _selected;
                _view.Collider(_overlay, def, pose, selected ? SelectedColor : i == _hovered ? HoverColor : ColliderColor, selected || i == _hovered);

                // Link to the parent body (the joint the ragdoll will create).
                string? parent = RagdollAuthoring.FindParentBody(_working, def.Bone, _boneLookup);
                if (parent != null && _boneLookup.TryGetValue(parent, out var parentBone))
                    _view.Line(_overlay, _boneLookup[def.Bone].Get<TransformComponent>().WorldMatrix.GetTranslation(),
                        parentBone.Get<TransformComponent>().WorldMatrix.GetTranslation(), LinkColor, 6, 2f);

                if (selected && def.Joint.Kind == RagdollJointKind.Hinge)
                {
                    var head = _boneLookup[def.Bone].Get<TransformComponent>().WorldMatrix;
                    Vector3 axis = Vector3.Transform(Vector3.Normalize(def.Joint.HingeAxis), BoneColliderMath.ExtractRotation(head));
                    _view.Line(_overlay, head.GetTranslation() - (axis * 0.12f).ToDouble(), head.GetTranslation() + (axis * 0.12f).ToDouble(), AxisColor, 8, 3f);
                }
                else if (selected && def.Joint.Kind == RagdollJointKind.Ball)
                {
                    // Swing cone rim at 0.15 m along the body's long axis.
                    var head = _boneLookup[def.Bone].Get<TransformComponent>().WorldMatrix.GetTranslation();
                    Vector3 axis = Vector3.Transform(Vector3.UnitY, pose.Rotation);
                    Vector3 u = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
                    Vector3 v = Vector3.Cross(axis, u);
                    float a = def.Joint.SwingLimitDegrees * MathF.PI / 180f;
                    _view.Circle(_overlay, head + (axis * (0.15f * MathF.Cos(a))).ToDouble(), u, v, 0.15f * MathF.Sin(a), AxisColor, 14, 3f);
                }
            }
        }

        _view.EndDots();
        UpdateBoneMarkers();
    }

    private void UpdateBoneMarkers()
    {
        if (!_root.IsAlive()) return;
        while (_rigReady && _boneMarkers.Count < _bones.Count)
        {
            Entity marker = Proto.SpawnWidget("ColEditorBoneMarker", parent: _overlay.IsAlive() ? _overlay : _root);
            if (marker == Entity.Null) break;
            _boneMarkers.Add(marker);
        }

        for (int i = 0; i < _boneMarkers.Count; i++)
        {
            Entity marker = _boneMarkers[i];
            if (!marker.IsAlive()) continue;
            bool visible = _rigReady && i < _bones.Count && SkeletonHierarchy.IsAlive(_bones[i]) &&
                           EditorViewport.TryProject(_bones[i].Get<TransformComponent>().WorldMatrix.GetTranslation(), out Vector2 screen);
            marker.Get<WidgetComponent>().Visible = visible;
            if (!visible) continue;

            EditorViewport.TryProject(_bones[i].Get<TransformComponent>().WorldMatrix.GetTranslation(), out Vector2 pos);
            marker.Get<WidgetRectComponent>().Position = pos;
            marker.Get<ListRowComponent>().Index = i;
            string name = _bones[i].Get<BoneComponent>().BoneName ?? string.Empty;
            marker.Get<WidgetPanelComponent>().Color = i == _boneIndex ? BoneSelectedColor
                : _working.Find(name) != null ? BoneHasBodyColor : BoneColor;
        }
    }

    // =====================================================================================================
    // Panel
    // =====================================================================================================

    private void RefreshUi()
    {
        _uiDirty = false;
        SetText(_status, _statusText);
        SetText(_modeLabel, "Edit: " + ModeNames[(int)_editing]);
        SetText(_filterLabel, $"{MeshEntityFilter.All[_filter].Name} ({_protoIds.Count})   v");
        SetText(_protoLabel, (_view.PreviewPrototype.Length > 0 ? _view.PreviewPrototype : "(none)"));
        SetText(_profileLabel, ProfileId + (_dirty ? " *" : ""));
        SetText(_spaceButton, Gizmo.Local ? "Axes: own" : "Axes: world");
        var listed = ListNames();
        int at = ListIndex();
        SetText(_bodyLabel, (at >= 0 ? $"{listed[at]}  ({at + 1}/{listed.Count})" : listed.Count > 0 ? $"pick one of {listed.Count}" : "none yet"));
        SetText(_addButton, _editing switch { Editing.Shapes => "Add shape", Editing.Sockets => "Add socket", _ => "Add / refit on bone" });
        SetText(Proto.FindWidget(_root, "ListTitle"), _editing switch { Editing.Shapes => "Shapes", Editing.Sockets => "Sockets", _ => "Bodies" });
        SetText(Proto.FindWidget(_root, "AutoFitButton"), _editing == Editing.Shapes ? "Box around model" : "Auto-fit skeleton");
        SetText(Proto.FindWidget(_root, "SaveLabel"), _editing == Editing.Sockets ? "Save on the entity" : "Save as");
        Show("ProfileGroup", _editing != Editing.Sockets);
        Show("GizmoSpaceButton", _editing != Editing.Bones);
        Show("ProfileIdInput", _editing != Editing.Sockets);
        Show("SimGroup", _editing == Editing.Bones);
        Show("BoneLabel", _editing != Editing.Shapes && _skeletal);
        if (_editing == Editing.Shapes) { RefreshShapesUi(); return; }

        string bone = BoneName(_boneIndex);
        SetText(_boneLabel, (bone.Length == 0 ? "(no skeleton yet)" : _editing == Editing.Bones && _working.Find(bone) != null ? bone + "  [body]" : bone));
        if (_editing == Editing.Sockets) { RefreshSocketsUi(); return; }

        if (_selected >= 0 && _selected < _working.Bodies.Count)
        {
            var b = _working.Bodies[_selected];
            string parent = _rigReady ? RagdollAuthoring.FindParentBody(_working, b.Bone, _boneLookup) ?? "(root)" : "?";
            float massSum = _working.Bodies.Sum(x => x.MassFraction);
            SetText(_selectedLabel, $"{b.Shape} {b.Zone}  {b.MassFraction / MathF.Max(1e-4f, massSum) * _working.TotalMass:0.0} kg\njoint {b.Joint.Kind} -> {parent}");
        }
        else
        {
            SetText(_selectedLabel, "No body selected (profile settings below).");
        }
    }

    private void Show(string widget, bool visible)
    {
        Entity w = Proto.FindWidget(_root, widget);
        if (w.IsAlive()) w.Get<WidgetComponent>().Visible = visible;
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
