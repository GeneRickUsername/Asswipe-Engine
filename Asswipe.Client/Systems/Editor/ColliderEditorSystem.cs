using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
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
/// <para>Loads an entity prototype with a skeleton into an isolated preview and edits a <see cref="RagdollProfilePrototype"/>
/// for it: one collider per bone (capsule, sphere, box or cylinder) with offset, rotation, per-axis scale, hit zone, mass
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

    public const string ScreenId = "ColliderEditor";
    public const string DefaultPrototype = "PlayerEntity";
    public static readonly Vector3D<double> PreviewOrigin = new(0.0, 5200.0, 0.0);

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

    private sealed record Prop(string Name, Func<string> Show, Action<int> Step);

    private EditorViewport _view = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null;
    private Entity _status, _protoLabel, _profileLabel, _boneLabel, _bodyLabel, _propLabel, _valueLabel, _selectedLabel, _profileInput, _stepButton;
    private readonly List<Entity> _boneMarkers = new();

    private readonly List<string> _protoIds = new();
    private int _protoIndex;
    private readonly List<string> _profileIds = new();
    private int _profileIndex;
    private RagdollProfilePrototype _working = new();
    private bool _rigReady;
    private readonly List<Entity> _bones = new();
    private readonly Dictionary<string, Entity> _boneLookup = new(StringComparer.Ordinal);
    private int _boneIndex;
    private int _selected = -1;
    private int _hovered = -1;
    private readonly List<Prop> _props = new();
    private int _propIndex;
    private bool _coarse;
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

    /// <summary>The viewport overlay pen (line/point stats for tests).</summary>
    public OverlayPen OverlayPen => _view.Pen;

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

        if (_shapeMode)
        {
            UpdateShapes();
            if (_uiDirty) RefreshUi();
            return;
        }

        if (SkeletonHierarchy.IsAlive(_view.Preview) && !_rigReady) TryInitializeRig();

        _view.UpdateCamera();
        if (_rigReady)
        {
            UpdateHover();
            UpdatePoke();
        }
        DrawOverlay();

        if (_uiDirty) RefreshUi();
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
        _profileLabel = Proto.FindWidget(root, "ProfileLabel");
        _boneLabel = Proto.FindWidget(root, "BoneLabel");
        _bodyLabel = Proto.FindWidget(root, "BodyLabel");
        _propLabel = Proto.FindWidget(root, "PropLabel");
        _valueLabel = Proto.FindWidget(root, "ValueLabel");
        _selectedLabel = Proto.FindWidget(root, "SelectedLabel");
        _profileInput = Proto.FindWidget(root, "ProfileIdInput");
        _stepButton = Proto.FindWidget(root, "StepButton");
        _modeButton = Proto.FindWidget(root, "ModeButton");
        _spaceButton = Proto.FindWidget(root, "GizmoSpaceButton");
        _addButton = Proto.FindWidget(root, "AddBodyButton");
        _boneMarkers.Clear();

        _protoIds.Clear();
        _protoIds.AddRange(_view.MeshPrototypeIds());
        _view.PlaceStage(PreviewOrigin);
        _view.EnsureCamera();

        string initial = _view.PreviewPrototype.Length > 0 && _protoIds.Contains(_view.PreviewPrototype) ? _view.PreviewPrototype
            : _protoIds.Contains(DefaultPrototype) ? DefaultPrototype
            : _protoIds.FirstOrDefault() ?? string.Empty;

        if (initial.Length > 0) LoadPrototype(initial);
        else SetStatus("No entity prototype with a LoadMesh component is loaded.");
        _uiDirty = true;
    }

    private void Detach()
    {
        StopSimulation();
        _view.Close();
        _root = _overlay = _status = _protoLabel = _profileLabel = _boneLabel = _bodyLabel = _propLabel = _valueLabel = _selectedLabel = _profileInput = _stepButton = Entity.Null;
        _boneMarkers.Clear();
        _rigReady = false;
        _shapeMode = false;
        _modeOverride = null;
        _modeButton = _spaceButton = _addButton = Entity.Null;
    }

    private void LoadPrototype(string id)
    {
        StopSimulation();
        _shapeMode = false;
        if (!_view.LoadPreview(id, out string error)) { SetStatus(error); return; }
        _protoIndex = Math.Max(0, _protoIds.IndexOf(id));
        _rigReady = false;
        _bones.Clear();
        _boneLookup.Clear();
        _selected = -1;
        _hovered = -1;

        if (LoadShapesFor(id)) return;

        // The prototype's own profile (Ragdoll component), else "<Prototype>Ragdoll".
        string profileId = _view.PrototypeRagdollProfile(id) ?? id + "Ragdoll";
        RefreshProfileList(profileId);
        LoadProfile(profileId);
        SetStatus($"Loading '{id}'...");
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
        _profileIndex = Math.Max(0, _profileIds.IndexOf(id));
        _selected = _working.Bodies.Count > 0 ? 0 : -1;
        _dirty = false;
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
        _boneIndex = 0;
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
        if (HandleShapes(action, text)) return;
        switch (action)
        {
            case "col:proto-prev":
            case "col:proto-next":
                if (_protoIds.Count == 0) break;
                _protoIndex = (_protoIndex + (action.EndsWith("next") ? 1 : -1) + _protoIds.Count) % _protoIds.Count;
                LoadPrototype(_protoIds[_protoIndex]);
                break;

            case "col:profile-prev":
            case "col:profile-next":
                if (_profileIds.Count == 0) break;
                _profileIndex = (_profileIndex + (action.EndsWith("next") ? 1 : -1) + _profileIds.Count) % _profileIds.Count;
                LoadProfile(_profileIds[_profileIndex]);
                break;

            case "col:autofit":
                AutoFit();
                break;

            case "col:revert":
                LoadProfile(_working.ID);
                break;

            case "col:bone-prev":
            case "col:bone-next":
                if (_bones.Count == 0) break;
                _boneIndex = (_boneIndex + (action.EndsWith("next") ? 1 : -1) + _bones.Count) % _bones.Count;
                SelectBodyForBone(BoneName(_boneIndex));
                break;

            case "col:bone-pick":
                if (widget.IsAlive() && widget.Has<ListRowComponent>())
                {
                    _boneIndex = Math.Clamp(widget.Get<ListRowComponent>().Index, 0, Math.Max(0, _bones.Count - 1));
                    SelectBodyForBone(BoneName(_boneIndex));
                }
                break;

            case "col:body-prev":
            case "col:body-next":
                if (_working.Bodies.Count == 0) break;
                SelectBody(((_selected < 0 ? 0 : _selected) + (action.EndsWith("next") ? 1 : -1) + _working.Bodies.Count) % _working.Bodies.Count);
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

            case "col:prop-prev":
            case "col:prop-next":
                if (_props.Count == 0) break;
                _propIndex = (_propIndex + (action.EndsWith("next") ? 1 : -1) + _props.Count) % _props.Count;
                break;

            case "col:val-dec":
            case "col:val-inc":
                if (_propIndex < 0 || _propIndex >= _props.Count) break;
                _props[_propIndex].Step(action.EndsWith("inc") ? 1 : -1);
                _dirty = true;
                string current = _props[_propIndex].Name;
                RebuildProps(); // shape/joint kind changes alter the property list
                _propIndex = Math.Max(0, _props.FindIndex(p => p.Name == current));
                break;

            case "col:step":
                _coarse = !_coarse;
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
            _profileIndex = Math.Max(0, _profileIds.IndexOf(id));
            _dirty = false;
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

    private float LengthStep => _coarse ? 0.02f : 0.005f;
    private float AngleStep => _coarse ? 15f : 5f;
    private float FractionStep => _coarse ? 0.02f : 0.005f;

    private static T Cycle<T>(T value, int dir) where T : struct, Enum
    {
        var values = Enum.GetValues<T>();
        int i = Array.IndexOf(values, value);
        return values[(i + dir + values.Length) % values.Length];
    }

    private static string M(float v) => $"{v:0.000} m";
    private static string D(float v) => $"{v:0} deg";

    private void RebuildProps()
    {
        if (_shapeMode) { RebuildShapeProps(); return; }
        _props.Clear();
        if (_selected >= 0 && _selected < _working.Bodies.Count)
        {
            var b = _working.Bodies[_selected];
            var j = b.Joint;
            AddShapeProps(b, includeZone: true);
            _props.Add(new Prop("Mass share", () => $"{b.MassFraction:0.000} ({b.MassFraction * _working.TotalMass:0.0} kg)", d => b.MassFraction = MathF.Max(0f, b.MassFraction + d * FractionStep)));
            _props.Add(new Prop("Joint", () => j.Kind.ToString(), d => j.Kind = Cycle(j.Kind, d)));
            switch (j.Kind)
            {
                case RagdollJointKind.Ball:
                    _props.Add(new Prop("Swing limit", () => D(j.SwingLimitDegrees), d => j.SwingLimitDegrees = Math.Clamp(j.SwingLimitDegrees + d * AngleStep, 1f, 179f)));
                    _props.Add(new Prop("Twist min", () => D(j.TwistMinDegrees), d => j.TwistMinDegrees = Math.Clamp(j.TwistMinDegrees + d * AngleStep, -179f, j.TwistMaxDegrees)));
                    _props.Add(new Prop("Twist max", () => D(j.TwistMaxDegrees), d => j.TwistMaxDegrees = Math.Clamp(j.TwistMaxDegrees + d * AngleStep, j.TwistMinDegrees, 179f)));
                    break;
                case RagdollJointKind.Hinge:
                    _props.Add(new Prop("Hinge axis", () => FormatAxis(j.HingeAxis), d => j.HingeAxis = NextAxis(j.HingeAxis, d)));
                    _props.Add(new Prop("Hinge min", () => D(j.HingeMinDegrees), d => j.HingeMinDegrees = Math.Clamp(j.HingeMinDegrees + d * AngleStep, -179f, j.HingeMaxDegrees)));
                    _props.Add(new Prop("Hinge max", () => D(j.HingeMaxDegrees), d => j.HingeMaxDegrees = Math.Clamp(j.HingeMaxDegrees + d * AngleStep, j.HingeMinDegrees, 179f)));
                    break;
            }
            if (j.Kind is RagdollJointKind.Ball or RagdollJointKind.Hinge)
                _props.Add(new Prop("Muscle strength", () => $"x{j.Strength:0.00}", d => j.Strength = MathF.Max(0f, j.Strength + d * (_coarse ? 0.25f : 0.05f))));
        }

        _props.Add(new Prop("Total mass", () => $"{_working.TotalMass:0.0} kg", d => _working.TotalMass = MathF.Max(1f, _working.TotalMass + d * (_coarse ? 10f : 1f))));
        _props.Add(new Prop("Friction", () => $"{_working.Friction:0.00}", d => _working.Friction = Math.Clamp(_working.Friction + d * 0.05f, 0f, 2f)));
        _propIndex = Math.Clamp(_propIndex, 0, _props.Count - 1);
        _uiDirty = true;
    }

    /// <summary>Shape, size, offset, rotation and scale properties shared by bone colliders and entity shapes.</summary>
    private void AddShapeProps(BoneColliderDefinition b, bool includeZone)
    {
        _props.Add(new Prop("Shape", () => b.Shape.ToString(), d => b.Shape = Cycle(b.Shape, d)));
        if (includeZone) _props.Add(new Prop("Hit zone", () => b.Zone.ToString(), d => b.Zone = Cycle(b.Zone, d)));
        if (b.Shape == ColliderShapeKind.Box)
        {
            _props.Add(new Prop("Size X", () => M(b.Size.X), d => b.Size.X = MathF.Max(0.005f, b.Size.X + d * LengthStep)));
            _props.Add(new Prop("Size Y", () => M(b.Size.Y), d => b.Size.Y = MathF.Max(0.005f, b.Size.Y + d * LengthStep)));
            _props.Add(new Prop("Size Z", () => M(b.Size.Z), d => b.Size.Z = MathF.Max(0.005f, b.Size.Z + d * LengthStep)));
        }
        else
        {
            _props.Add(new Prop("Radius", () => M(b.Radius), d => b.Radius = MathF.Max(0.005f, b.Radius + d * LengthStep)));
            if (b.Shape != ColliderShapeKind.Sphere)
                _props.Add(new Prop("Length", () => M(b.Length), d => b.Length = MathF.Max(0f, b.Length + d * LengthStep)));
        }
        _props.Add(new Prop("Offset X", () => M(b.Offset.X), d => b.Offset.X += d * LengthStep));
        _props.Add(new Prop("Offset Y", () => M(b.Offset.Y), d => b.Offset.Y += d * LengthStep));
        _props.Add(new Prop("Offset Z", () => M(b.Offset.Z), d => b.Offset.Z += d * LengthStep));
        foreach (var (axisName, axis) in new[] { ("X", Vector3.UnitX), ("Y", Vector3.UnitY), ("Z", Vector3.UnitZ) })
        {
            _props.Add(new Prop($"Rotate {axisName}", () => FormatEuler(b.Rotation),
                d => b.Rotation = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(axis, d * AngleStep * MathF.PI / 180f), b.Rotation))));
        }
        _props.Add(new Prop("Scale (all)", () => $"[{b.Scale.X:0.00} {b.Scale.Y:0.00} {b.Scale.Z:0.00}]", d => b.Scale = Vector3.Max(new Vector3(0.05f), b.Scale * (1f + d * (_coarse ? 0.1f : 0.025f)))));
        _props.Add(new Prop("Scale Y (length)", () => $"{b.Scale.Y:0.00}", d => b.Scale.Y = MathF.Max(0.05f, b.Scale.Y + d * (_coarse ? 0.1f : 0.025f))));
    }

    private static readonly Vector3[] Axes = { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };

    private static Vector3 NextAxis(Vector3 axis, int dir)
    {
        int i = Array.FindIndex(Axes, a => Vector3.DistanceSquared(a, Vector3.Normalize(axis)) < 1e-4f);
        return Axes[((i < 0 ? 0 : i) + dir + Axes.Length) % Axes.Length];
    }

    private static string FormatAxis(Vector3 a) =>
        Math.Abs(a.X) > 0.9f ? (a.X > 0 ? "+X" : "-X") : Math.Abs(a.Y) > 0.9f ? (a.Y > 0 ? "+Y" : "-Y") : Math.Abs(a.Z) > 0.9f ? (a.Z > 0 ? "+Z" : "-Z") : $"[{a.X:0.0} {a.Y:0.0} {a.Z:0.0}]";

    private static string FormatEuler(Quaternion q)
    {
        Vector3 e = global::QuaternionExtensions.ToEulerZYX(q) * (180f / MathF.PI);
        return $"[{e.X:0} {e.Y:0} {e.Z:0}]";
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
            var origin = _view.Origin.ToFloat();
            _floor = _bepu.AddStaticBox(origin - new Vector3(0f, 0.25f, 0f), new Vector3(20f, 0.5f, 20f));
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
        if (_shapeMode) { RefreshShapesUi(); return; }
        SetText(_status, _statusText);
        SetText(_protoLabel, _view.PreviewPrototype.Length > 0 ? _view.PreviewPrototype : "(none)");
        SetText(_profileLabel, _working.ID + (_dirty ? " *" : ""));
        string bone = BoneName(_boneIndex);
        SetText(_boneLabel, bone.Length > 0 ? (_working.Find(bone) != null ? bone + "  [body]" : bone) : "(no skeleton yet)");
        SetText(_bodyLabel, _selected >= 0 ? $"{_selected + 1}/{_working.Bodies.Count}  {_working.Bodies[_selected].Bone}" : $"- /{_working.Bodies.Count}");
        SetText(_propLabel, _propIndex >= 0 && _propIndex < _props.Count ? _props[_propIndex].Name : "-");
        SetText(_valueLabel, _propIndex >= 0 && _propIndex < _props.Count ? _props[_propIndex].Show() : "-");
        SetText(_stepButton, _coarse ? "coarse" : "fine");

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
