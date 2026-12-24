using Asswipe.Shared.Prototypes.Body;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.YAML;
using Silk.NET.Input;
using Silk.NET.Maths;
using Asswipe.Client.Graphics.Overlay;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Drives the "ArmorEditor" screen (Editor Selector > Armor Editor).
///
/// <para>It opens on armor pieces (ArmorEditorSystem.Pieces.cs): a piece entity on its own, no character, panels drawn as
/// wireframes. "Edit: profile" switches to the profile mode below, the only one that loads a character.</para>
///
/// <para>Profile mode: loads an entity prototype and its ragdoll profile's bone colliders, and edits an <see cref="ArmorProfilePrototype"/>
/// for it: plates on colliders (facing normal, coverage cone, slope angle, stacking order) and each plate's layers
/// (material, thickness). Plate coverage is drawn as a rim on the collider; colliders with armor are tinted.</para>
///
/// <para>Clicking a collider selects its bone and remembers the clicked surface point. "Test hit" resolves the chosen
/// round or weapon against the working armor at that point from the camera direction, through the same
/// <see cref="DamageModel"/> (and BallisticPenetrationCalculatorSystem) the game uses, and prints the outcome.</para>
///
/// Save writes <c>Assets/Prototypes/Armor/&lt;id&gt;.yml</c> and registers it, so characters wearing it pick it up at once.
/// </summary>
public sealed partial class ArmorEditorSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private AnimationEvaluationSystem _evaluation = default!;
    [Dependency] private DamageSystem _damage = default!;

    public const string ScreenId = "ArmorEditor";
    public const string DefaultPrototype = "PlayerEntity";
    public static readonly Vector3D<double> PreviewOrigin = new(0.0, 5200.0, 0.0);

    private static readonly Vector4 BareColor = new(0.6f, 0.6f, 0.65f, 0.45f);
    private static readonly Vector4 ArmoredColor = new(0.35f, 0.75f, 1.0f, 0.85f);
    private static readonly Vector4 SelectedBoneColor = new(1.0f, 0.78f, 0.25f, 1.0f);
    private static readonly Vector4 HoverColor = new(1.0f, 0.3f, 0.25f, 1.0f);
    private static readonly Vector4 PlateColor = new(1.0f, 0.55f, 0.15f, 1.0f);
    private static readonly Vector4 OtherPlateColor = new(0.3f, 0.95f, 0.5f, 0.9f);
    private static readonly Vector4 TestColor = new(1.0f, 0.2f, 0.9f, 1.0f);

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    private sealed record Prop(string Name, Func<string> Show, Action<int> Step);

    private EditorViewport _view = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null;
    private Entity _status, _protoLabel, _profileLabel, _boneLabel, _plateLabel, _propLabel, _valueLabel, _layerLabel, _layerValue,
        _presetLabel, _weaponLabel, _resultLabel, _summaryLabel, _profileInput, _stepButton;

    private readonly List<string> _protoIds = new();
    private int _protoIndex;
    private readonly List<string> _profileIds = new();
    private int _profileIndex;
    private ArmorProfilePrototype _working = new();
    private RagdollProfilePrototype? _colliders;
    private bool _rigReady;
    private readonly Dictionary<string, Entity> _boneLookup = new(StringComparer.Ordinal);
    private int _bodyIndex = -1;
    private int _hoveredBody = -1;
    private int _plate = -1;
    private int _layer;
    private readonly List<Prop> _props = new();
    private int _propIndex;
    private int _presetIndex;
    private bool _coarse;
    private bool _dirty;
    private string _statusText = string.Empty, _resultText = string.Empty;
    private bool _uiDirty = true;

    private readonly List<string> _weapons = new();
    private int _weaponIndex;
    private Vector3D<double>? _testPoint;
    private Vector3 _testNormal;
    private readonly List<ArmorStackEntry> _stack = new();
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();

    public ArmorProfilePrototype Working => _working;
    public Entity PreviewEntity => _view?.Preview ?? Entity.Null;
    public int SelectedPlate => _plate;
    public string ResultText => _resultText;
    public string StatusText => _statusText;
    public bool RigReady => _rigReady;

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

        if (!_pieceMode && SkeletonHierarchy.IsAlive(_view.Preview) && !_rigReady) TryInitializeRig();
        UpdatePieces();

        _view.UpdateCamera(blockMouse: _pieceMode && Gizmo.Dragging);
        if (_pieceMode) UpdatePieceGizmoAndPicking();
        else if (_rigReady) UpdateHover();
        DrawOverlay();
        if (_uiDirty) RefreshUi();
    }

    // =====================================================================================================
    // Attach / load
    // =====================================================================================================

    private void Attach(Entity root)
    {
        _root = root;
        _overlay = Proto.FindWidget(root, "Overlay");
        _status = Proto.FindWidget(root, "StatusLabel");
        _protoLabel = Proto.FindWidget(root, "ProtoLabel");
        _profileLabel = Proto.FindWidget(root, "ProfileLabel");
        _boneLabel = Proto.FindWidget(root, "BoneLabel");
        _plateLabel = Proto.FindWidget(root, "PlateLabel");
        _propLabel = Proto.FindWidget(root, "PropLabel");
        _valueLabel = Proto.FindWidget(root, "ValueLabel");
        _layerLabel = Proto.FindWidget(root, "LayerLabel");
        _layerValue = Proto.FindWidget(root, "LayerValue");
        _presetLabel = Proto.FindWidget(root, "PresetLabel");
        _weaponLabel = Proto.FindWidget(root, "WeaponLabel");
        _resultLabel = Proto.FindWidget(root, "ResultLabel");
        _summaryLabel = Proto.FindWidget(root, "SummaryLabel");
        _profileInput = Proto.FindWidget(root, "ProfileIdInput");
        _stepButton = Proto.FindWidget(root, "StepButton");

        _weapons.Clear();
        _weapons.AddRange(Proto.EnumeratePrototypes<AmmoPrototype>().Select(a => a.ID).OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
        _weapons.AddRange(DamagePresets.Melee.Select(m => m.Name));

        _protoIds.Clear();
        _protoIds.AddRange(_view.MeshPrototypeIds().Where(id => _view.PrototypeRagdollProfile(id) != null));
        _view.PlaceStage(PreviewOrigin);
        _view.EnsureCamera();

        // Pieces mode (the default) loads no character: only the armor piece. The profile mode loads one when it is entered.
        RefreshProfileList(null);
        _view.FocusOffset = new Vector3(0f, PieceLift, 0f);
        AttachPieces(root);
        if (!_pieceMode)
        {
            string initial = _protoIds.Contains(DefaultPrototype) ? DefaultPrototype : _protoIds.FirstOrDefault() ?? string.Empty;
            if (initial.Length > 0) LoadPrototype(initial);
            else SetStatus("No entity prototype has a Ragdoll component: author bone colliders in the Skeleton Collider Editor first.");
        }
        else if (!HasPiece) SetStatus("No armor pieces yet: type an id and press Import / new.");
        _uiDirty = true;
    }

    private void Detach()
    {
        DetachPieces();
        _view.Close();
        _root = _overlay = _status = _protoLabel = _profileLabel = _boneLabel = _plateLabel = _propLabel = _valueLabel = _layerLabel =
            _layerValue = _presetLabel = _weaponLabel = _resultLabel = _summaryLabel = _profileInput = _stepButton = Entity.Null;
        _rigReady = false;
    }

    public void LoadPrototype(string id)
    {
        if (!_view.LoadPreview(id, out string error)) { SetStatus(error); return; }
        _protoIndex = Math.Max(0, _protoIds.IndexOf(id));
        _rigReady = false;
        _boneLookup.Clear();
        _bodyIndex = _hoveredBody = -1;
        _testPoint = null;

        string? ragdoll = _view.PrototypeRagdollProfile(id);
        _colliders = ragdoll != null ? Proto.TryIndex<RagdollProfilePrototype>(ragdoll) : null;

        string profileId = _view.PrototypeComponentField(id, "Armor", "profile") ?? id + "Armor";
        RefreshProfileList(profileId);
        LoadProfile(profileId);
        SetStatus(_colliders == null ? $"'{id}' has no ragdoll profile '{ragdoll}': author its colliders first." : $"Loading '{id}'...");
    }

    private void RefreshProfileList(string? include)
    {
        _profileIds.Clear();
        _profileIds.AddRange(Proto.EnumeratePrototypes<ArmorProfilePrototype>().Select(p => p.ID));
        if (include != null && !_profileIds.Contains(include)) _profileIds.Add(include);
        _profileIds.Sort(StringComparer.OrdinalIgnoreCase);
    }

    private void LoadProfile(string id)
    {
        var saved = Proto.TryIndex<ArmorProfilePrototype>(id);
        _working = saved != null ? ArmorAuthoring.Clone(saved) : new ArmorProfilePrototype { ID = id, Skeleton = _view.PreviewPrototype };
        _profileIndex = Math.Max(0, _profileIds.IndexOf(id));
        _plate = _working.Plates.Count > 0 ? 0 : -1;
        _layer = 0;
        _dirty = false;
        SetText(_profileInput, id);
        RebuildProps();
        SetStatus(saved != null ? $"Armor '{id}': {_working.Plates.Count} plates." : $"'{id}' is new: apply a preset or add plates on colliders.");
    }

    private void TryInitializeRig()
    {
        if (_evaluation.GetRestPose(_view.Preview) == null) return;
        SkeletonHierarchy.BuildBoneNameMap(_view.Preview, _boneLookup);
        _rigReady = true;
        if (_plate >= 0) SelectPlate(_plate);
        RebuildPieceRows(); // the Bone row steps through the rig's bones
        SetStatus($"{_view.PreviewPrototype}: {_colliders?.Bodies.Count ?? 0} colliders, armor '{_working.ID}' has {_working.Plates.Count} plates.");
    }

    // =====================================================================================================
    // Actions
    // =====================================================================================================

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("arm:", StringComparison.Ordinal) || IsPieceAction(ev.Action)) _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith("arm:", StringComparison.Ordinal) || IsPieceAction(ev.Action)) _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    private static int Dir(string action) => action.EndsWith("next") || action.EndsWith("inc") ? 1 : -1;

    /// <summary>Runs an editor action by name (buttons, console and tests use the same path).</summary>
    public void Handle(string action, Entity widget = default, string text = "")
    {
        _uiDirty = true;
        if (HandlePieces(action, widget, text)) return;
        bool wasDirty = _dirty;
        HandleProfile(action, text);
        // In pieces mode the layer / material / thickness controls edit the selected panel: that dirties the piece.
        if (_pieceMode && _dirty && !wasDirty) { _dirty = false; _pieceDirty = true; }
    }

    private void HandleProfile(string action, string text)
    {
        switch (action)
        {
            case "arm:proto-prev":
            case "arm:proto-next":
                if (_protoIds.Count == 0) break;
                _protoIndex = (_protoIndex + Dir(action) + _protoIds.Count) % _protoIds.Count;
                LoadPrototype(_protoIds[_protoIndex]);
                break;

            case "arm:profile-prev":
            case "arm:profile-next":
                if (_profileIds.Count == 0) break;
                _profileIndex = (_profileIndex + Dir(action) + _profileIds.Count) % _profileIds.Count;
                LoadProfile(_profileIds[_profileIndex]);
                break;

            case "arm:revert":
                LoadProfile(_working.ID);
                break;

            case "arm:preset-prev":
            case "arm:preset-next":
                _presetIndex = (_presetIndex + Dir(action) + ArmorAuthoring.Presets.Length) % ArmorAuthoring.Presets.Length;
                break;

            case "arm:preset-apply":
                ApplyPreset(ArmorAuthoring.Presets[_presetIndex]);
                break;

            case "arm:body-prev":
            case "arm:body-next":
                if (_colliders == null || _colliders.Bodies.Count == 0) break;
                SelectBody(((_bodyIndex < 0 ? 0 : _bodyIndex) + Dir(action) + _colliders.Bodies.Count) % _colliders.Bodies.Count);
                break;

            case "arm:plate-prev":
            case "arm:plate-next":
                if (_working.Plates.Count == 0) break;
                SelectPlate(((_plate < 0 ? 0 : _plate) + Dir(action) + _working.Plates.Count) % _working.Plates.Count);
                break;

            case "arm:plate-add":
                AddPlate();
                break;

            case "arm:plate-remove":
                if (_plate < 0 || _plate >= _working.Plates.Count) break;
                SetStatus($"Removed '{_working.Plates[_plate].Name}'.");
                _working.Plates.RemoveAt(_plate);
                SelectPlate(Math.Min(_plate, _working.Plates.Count - 1));
                _dirty = true;
                break;

            case "arm:plate-mirror":
                MirrorPlate();
                break;

            case "arm:plate-face":
                FacePlateAtCamera();
                break;

            case "arm:prop-prev":
            case "arm:prop-next":
                if (_props.Count == 0) break;
                _propIndex = (_propIndex + Dir(action) + _props.Count) % _props.Count;
                break;

            case "arm:val-dec":
            case "arm:val-inc":
                if (_propIndex < 0 || _propIndex >= _props.Count) break;
                _props[_propIndex].Step(Dir(action));
                _dirty = true;
                break;

            case "arm:layer-prev":
            case "arm:layer-next":
                if (CurrentPlate is not { Layers.Count: > 0 } lp) break;
                _layer = (_layer + Dir(action) + lp.Layers.Count) % lp.Layers.Count;
                break;

            case "arm:layer-add":
                if (CurrentPlate is not { } ap) { SetStatus("Select a plate first."); break; }
                ap.Layers.Insert(Math.Min(ap.Layers.Count, _layer + (ap.Layers.Count > 0 ? 1 : 0)),
                    new ArmorLayerDefinition { Material = ap.Layers.Count > 0 ? ap.Layers[Math.Min(_layer, ap.Layers.Count - 1)].Material : FirstMaterial(), ThicknessMm = 2f });
                _layer = Math.Min(ap.Layers.Count - 1, _layer + (ap.Layers.Count > 1 ? 1 : 0));
                _dirty = true;
                break;

            case "arm:layer-remove":
                if (CurrentPlate is not { Layers.Count: > 0 } rp) break;
                rp.Layers.RemoveAt(Math.Min(_layer, rp.Layers.Count - 1));
                _layer = Math.Clamp(_layer, 0, Math.Max(0, rp.Layers.Count - 1));
                _dirty = true;
                break;

            case "arm:mat-prev":
            case "arm:mat-next":
                if (CurrentLayer is not { } ml) break;
                var mats = Proto.EnumeratePrototypes<LayerMaterialPrototype>().Where(m => m.Hard).Select(m => m.ID).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
                if (mats.Count == 0) break;
                int mi = mats.IndexOf(ml.Material.Id ?? string.Empty);
                ml.Material = mats[((mi < 0 ? 0 : mi) + Dir(action) + mats.Count) % mats.Count];
                _dirty = true;
                break;

            case "arm:thick-dec":
            case "arm:thick-inc":
                if (CurrentLayer is not { } tl) break;
                float step = _coarse ? 1f : 0.25f;
                tl.ThicknessMm = MathF.Round(MathF.Max(0.25f, tl.ThicknessMm + (action.EndsWith("inc") ? step : -step)) * 4f) / 4f;
                _dirty = true;
                break;

            case "arm:step":
                _coarse = !_coarse;
                break;

            case "arm:weapon-prev":
            case "arm:weapon-next":
                if (_weapons.Count == 0) break;
                _weaponIndex = (_weaponIndex + Dir(action) + _weapons.Count) % _weapons.Count;
                break;

            case "arm:test":
                TestHit();
                break;

            case "arm:save":
                Save((text.Length > 0 ? text : GetText(_profileInput)).Trim());
                break;
        }
    }

    private ArmorPlateDefinition? CurrentPlate => _pieceMode ? CurrentPanel : _plate >= 0 && _plate < _working.Plates.Count ? _working.Plates[_plate] : null;

    private ArmorLayerDefinition? CurrentLayer =>
        CurrentPlate is { Layers.Count: > 0 } p ? p.Layers[Math.Clamp(_layer, 0, p.Layers.Count - 1)] : null;

    private BoneColliderDefinition? SelectedBody =>
        _colliders != null && _bodyIndex >= 0 && _bodyIndex < _colliders.Bodies.Count ? _colliders.Bodies[_bodyIndex] : null;

    private string FirstMaterial() =>
        Proto.EnumeratePrototypes<LayerMaterialPrototype>().Where(m => m.Hard).Select(m => m.ID).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? "MildSteel";

    public void SelectBody(int index)
    {
        _bodyIndex = _colliders != null && index >= 0 && index < _colliders.Bodies.Count ? index : -1;
        // Jump to the first plate on that bone, if any.
        if (SelectedBody is { } body)
        {
            int plate = _working.Plates.FindIndex(p => p.Covers(body.Bone, body.Zone));
            if (plate >= 0) SelectPlate(plate);
        }
        _uiDirty = true;
    }

    public void SelectPlate(int index)
    {
        _plate = index >= 0 && index < _working.Plates.Count ? index : -1;
        _layer = 0;
        if (CurrentPlate is { } p && _colliders != null)
        {
            int body = p.Bone.Length > 0 ? _colliders.Bodies.FindIndex(b => b.Bone == p.Bone) : _colliders.Bodies.FindIndex(b => p.Zones.Contains(b.Zone));
            if (body >= 0) _bodyIndex = body;
        }
        RebuildProps();
        _uiDirty = true;
    }

    private Quaternion? BoneRotation(string bone) =>
        _boneLookup.TryGetValue(bone, out var b) && SkeletonHierarchy.IsAlive(b)
            ? BoneColliderMath.ExtractRotation(b.Get<TransformComponent>().WorldMatrix) : null;

    public void ApplyPreset(string preset)
    {
        if (!_rigReady || _colliders == null) { SetStatus("The preview skeleton or its colliders are not ready."); return; }
        var rootRot = _view.Preview.Get<TransformComponent>().Rotation;
        var built = ArmorAuthoring.Preset(preset, _working.ID, _view.PreviewPrototype, _colliders, BoneRotation,
            Vector3.Transform(Vector3.UnitZ, rootRot), Vector3.Transform(Vector3.UnitY, rootRot));
        _working.Plates = built.Plates;
        _working.Skeleton = _view.PreviewPrototype;
        SelectPlate(_working.Plates.Count > 0 ? 0 : -1);
        _dirty = true;
        SetStatus($"Applied the {preset} preset: {_working.Plates.Count} plates. Adjust, test, then Save.");
    }

    private void AddPlate()
    {
        if (SelectedBody is not { } body) { SetStatus("Click a collider (or pick a body) first."); return; }
        Vector3 normal = Vector3.UnitZ;
        if (_testPoint is { } tp && BoneRotation(body.Bone) is { } rot)
            normal = Vector3.Normalize(Vector3.Transform(_testNormal, Quaternion.Inverse(rot)));
        else if (BoneRotation(body.Bone) is { } rot2)
            normal = Vector3.Normalize(Vector3.Transform(Vector3.Transform(Vector3.UnitZ, _view.Preview.Get<TransformComponent>().Rotation), Quaternion.Inverse(rot2)));

        _working.Plates.Add(new ArmorPlateDefinition
        {
            Name = $"Plate ({body.Bone})",
            Bone = body.Bone,
            Normal = normal,
            CoverageDegrees = 70f,
            Order = 1,
            Layers = { new ArmorLayerDefinition { Material = FirstMaterial(), ThicknessMm = 2f } }
        });
        SelectPlate(_working.Plates.Count - 1);
        _dirty = true;
        SetStatus($"Added a plate on '{body.Bone}' facing the clicked point (or the rig's front).");
    }

    /// <summary>Copies the selected plate to the mirrored bone (.L / .R), reflecting its facing across the rig's X.</summary>
    private void MirrorPlate()
    {
        if (CurrentPlate is not { } p || p.Bone.Length == 0) { SetStatus("Select a plate on a specific bone to mirror."); return; }
        string other = p.Bone.EndsWith(".L") ? p.Bone[..^2] + ".R" : p.Bone.EndsWith(".R") ? p.Bone[..^2] + ".L"
                     : p.Bone.EndsWith("_L") ? p.Bone[..^2] + "_R" : p.Bone.EndsWith("_R") ? p.Bone[..^2] + "_L" : string.Empty;
        if (other.Length == 0 || BoneRotation(p.Bone) is not { } rot || BoneRotation(other) is not { } otherRot)
        {
            SetStatus($"'{p.Bone}' has no left/right counterpart.");
            return;
        }
        var rootRot = _view.Preview.Get<TransformComponent>().Rotation;
        Vector3 world = Vector3.Transform(p.Normal, rot);
        Vector3 rigLocal = Vector3.Transform(world, Quaternion.Inverse(rootRot));
        rigLocal.X = -rigLocal.X;
        Vector3 mirroredWorld = Vector3.Transform(rigLocal, rootRot);

        var copy = ArmorAuthoring.Clone(p);
        copy.Bone = other;
        copy.Name = p.Name.Replace(p.Bone, other);
        if (copy.Name == p.Name) copy.Name += " (mirror)";
        copy.Normal = Vector3.Normalize(Vector3.Transform(mirroredWorld, Quaternion.Inverse(otherRot)));
        int existing = _working.Plates.FindIndex(x => x.Bone == other && x.Name == copy.Name);
        if (existing >= 0) _working.Plates[existing] = copy;
        else _working.Plates.Add(copy);
        SelectPlate(existing >= 0 ? existing : _working.Plates.Count - 1);
        _dirty = true;
        SetStatus($"Mirrored to '{other}'.");
    }

    private void FacePlateAtCamera()
    {
        if (CurrentPlate is not { Bone.Length: > 0 } p || BoneRotation(p.Bone) is not { } rot) { SetStatus("Select a plate on a specific bone."); return; }
        _view.Basis(out Vector3 forward, out _, out _);
        p.Normal = Vector3.Normalize(Vector3.Transform(-forward, Quaternion.Inverse(rot)));
        _dirty = true;
        SetStatus($"'{p.Name}' now faces the camera.");
    }

    /// <summary>Resolves the selected round/weapon at the last clicked point (or the selected plate's centre) from the camera.</summary>
    public void TestHit()
    {
        if (_pieceMode) { TestPieceHit(); return; }
        if (!_rigReady || _colliders == null) return;
        _view.Basis(out Vector3 forward, out _, out _);

        BoneColliderDefinition? body = SelectedBody;
        Vector3D<double> point;
        Vector3 normal;
        if (_testPoint is { } tp && body != null)
        {
            point = tp;
            normal = _testNormal;
        }
        else if (body != null && _boneLookup.TryGetValue(body.Bone, out var bone))
        {
            var pose = BoneColliderMath.GetWorldPose(bone.Get<TransformComponent>().WorldMatrix, body);
            if (!BoneColliderMath.Raycast(body, pose, pose.Center - (forward * 3f).ToDouble(), forward, 6f, out var h)) { SetStatus("Could not find the collider surface."); return; }
            point = h.Point;
            normal = h.Normal;
        }
        else { SetStatus("Click a collider to test a hit."); return; }

        var input = TestInput().WithDirection(forward);
        Vector3 local = BoneRotation(body.Bone) is { } rot ? Vector3.Transform(normal, Quaternion.Inverse(rot)) : normal;
        DamageModel.CollectStack(_working, null, body.Bone, body.Zone, local, _stack);
        PrependPanels(point, forward);
        var result = _damage.Evaluate(input, normal, _stack, body.Zone);
        _testPoint = point;
        _testNormal = normal;
        string plates = _stack.Count == 0 ? "no armor" : string.Join(" + ", _stack.Select(s => s.Plate.Name));
        _resultText = $"{_weapons[_weaponIndex]} -> {body.Bone} ({body.Zone})\n{plates}\n{result.Outcome}: {result.BodyDamage:0.0} dmg, {result.Impulse:0.0} N*s\n" +
                      $"obliq {result.ObliquityDegrees:0} deg, {result.LayersPierced} layers pierced\nexit {result.ResidualVelocityMps:0} m/s, recoil {result.Recoil:0.00}";
        SetStatus($"Test: {result.Outcome}, {result.BodyDamage:0.0} damage.");
    }

    /// <summary>Damage input for the selected weapon entry (ammo at muzzle velocity, or a melee/throw preset).</summary>
    private DamageInput TestInput()
    {
        string name = _weapons.Count > 0 ? _weapons[Math.Clamp(_weaponIndex, 0, _weapons.Count - 1)] : string.Empty;
        var ammo = Proto.TryIndex<AmmoPrototype>(name);
        if (ammo != null) return ammo.ToInput();
        return DamagePresets.TryGet(name, out var input) ? input : DamagePresets.Melee[0].Input;
    }

    /// <summary>Selects a weapon entry by name (tests / console).</summary>
    public bool SelectWeapon(string name)
    {
        int i = _weapons.FindIndex(w => string.Equals(w, name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return false;
        _weaponIndex = i;
        _uiDirty = true;
        return true;
    }

    /// <summary>Sets the test point to where a ray from the camera hits the named bone's collider (tests / console).</summary>
    public bool AimAt(string bone)
    {
        if (_colliders == null) return false;
        int i = _colliders.Bodies.FindIndex(b => b.Bone == bone);
        if (i < 0) return false;
        _testPoint = null;
        SelectBody(i);
        return true;
    }

    private void Save(string id)
    {
        if (!PrototypeFileWriter.IsValidId(id)) { SetStatus("Armor ids may use letters, digits, '_', '-' and '.'."); return; }
        _working.ID = id;
        if (!_working.Skeleton.IsValid) _working.Skeleton = _view.PreviewPrototype;
        try
        {
            string path = ArmorAuthoring.Save(_working);
            Proto.RegisterDataPrototype(ArmorAuthoring.Clone(_working));
            RefreshProfileList(id);
            _profileIndex = Math.Max(0, _profileIds.IndexOf(id));
            _dirty = false;
            SetText(_profileInput, id);
            SetStatus($"Saved '{id}' ({_working.Plates.Count} plates) to {path}");
        }
        catch (Exception ex)
        {
            LogError($"Saving armor profile '{id}' failed: {ex.Message}");
            SetStatus($"Save failed: {ex.Message}");
        }
    }

    // =====================================================================================================
    // Plate properties
    // =====================================================================================================

    private static string D(float v) => $"{v:0} deg";

    private void RebuildProps()
    {
        _props.Clear();
        if (!_pieceMode && CurrentPlate is { } p)
        {
            _props.Add(new Prop("Coverage", () => p.CoverageDegrees >= 179.9f ? "full wrap" : D(p.CoverageDegrees),
                d => p.CoverageDegrees = Math.Clamp(p.CoverageDegrees + d * (_coarse ? 20f : 5f), 5f, 180f)));
            _props.Add(new Prop("Slope angle", () => D(p.AngleDegrees), d => p.AngleDegrees = Math.Clamp(p.AngleDegrees + d * (_coarse ? 10f : 2.5f), 0f, 80f)));
            _props.Add(new Prop("Order (outer >)", () => p.Order.ToString(), d => p.Order += d));
            foreach (var (axisName, axis) in new[] { ("X", Vector3.UnitX), ("Y", Vector3.UnitY), ("Z", Vector3.UnitZ) })
                _props.Add(new Prop($"Tilt facing {axisName}", () => $"[{p.Normal.X:0.00} {p.Normal.Y:0.00} {p.Normal.Z:0.00}]",
                    d => p.Normal = Vector3.Normalize(Vector3.Transform(p.Normal, Quaternion.CreateFromAxisAngle(axis, d * (_coarse ? 15f : 5f) * MathF.PI / 180f)))));
            _props.Add(new Prop("Covers", () => p.Bone.Length > 0 ? $"bone {p.Bone}" : $"zones {string.Join(",", p.Zones)}", d =>
            {
                // Toggle between this bone only and every collider of the bone's zone (e.g. both forearms).
                var body = _colliders?.Find(p.Bone);
                if (p.Bone.Length > 0 && body != null) { p.Zones = new List<HitZone> { body.Zone }; p.Bone = string.Empty; }
                else if (p.Bone.Length == 0 && SelectedBody is { } sel) { p.Bone = sel.Bone; p.Zones.Clear(); }
            }));
        }
        _propIndex = Math.Clamp(_propIndex, 0, Math.Max(0, _props.Count - 1));
        _uiDirty = true;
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
        _hoveredBody = -1;
        if (_colliders == null || Input.IsMouseCapturedByUi || !EditorViewport.TryMouseRay(out var origin, out var dir)) return;

        float best = float.MaxValue;
        ColliderHit bestHit = default;
        for (int i = 0; i < _colliders.Bodies.Count; i++)
        {
            var pose = PoseOf(_colliders.Bodies[i], out bool ok);
            if (!ok) continue;
            if (BoneColliderMath.Raycast(_colliders.Bodies[i], pose, origin, dir, 1000f, out var hit) && hit.Distance < best)
            {
                best = hit.Distance;
                bestHit = hit;
                _hoveredBody = i;
            }
        }

        if (_hoveredBody >= 0 && Input.IsMouseButtonPressed(MouseButton.Left))
        {
            SelectBody(_hoveredBody);
            _testPoint = bestHit.Point;
            _testNormal = bestHit.Normal;
        }
    }

    private void DrawOverlay()
    {
        if (!_overlay.IsAlive()) return;
        _view.BeginDots(_overlay);

        if (_pieceMode)
        {
            DrawPieceOverlay();
            if (_testPoint is { } ptp)
            {
                _view.Dot(_overlay, ptp, TestColor, 9f);
                _view.Line(_overlay, ptp, ptp + (_testNormal * 0.08f).ToDouble(), TestColor, 5, 3f);
            }
        }
        else if (_rigReady && _colliders != null)
        {
            for (int i = 0; i < _colliders.Bodies.Count; i++)
            {
                var def = _colliders.Bodies[i];
                var pose = PoseOf(def, out bool ok);
                if (!ok) continue;
                bool armored = _working.Plates.Any(p => p.Covers(def.Bone, def.Zone));
                Vector4 color = i == _bodyIndex ? SelectedBoneColor : i == _hoveredBody ? HoverColor : armored ? ArmoredColor : BareColor;
                _view.Collider(_overlay, def, pose, color, i == _bodyIndex || i == _hoveredBody);

                // Coverage rims of the plates on this collider.
                for (int p = 0; p < _working.Plates.Count; p++)
                {
                    var plate = _working.Plates[p];
                    if (!plate.Covers(def.Bone, def.Zone) || BoneRotation(def.Bone) is not { } rot) continue;
                    if (p != _plate && i != _bodyIndex) continue;
                    DrawCoverage(plate, def, pose, rot, p == _plate ? PlateColor : OtherPlateColor);
                }
            }

            if (_testPoint is { } tp)
            {
                _view.Dot(_overlay, tp, TestColor, 9f);
                _view.Line(_overlay, tp, tp + (_testNormal * 0.12f).ToDouble(), TestColor, 5, 3f);
            }
        }

        _view.EndDots();
    }

    private void DrawCoverage(ArmorPlateDefinition plate, BoneColliderDefinition def, in ColliderPose pose, Quaternion boneRot, Vector4 color)
    {
        Vector3 n = Vector3.Normalize(Vector3.Transform(plate.Normal.LengthSquared() > 1e-8f ? plate.Normal : Vector3.UnitZ, boneRot));
        float r = MathF.Max(BoneColliderMath.ScaledRadius(def), def.Shape == ColliderShapeKind.Box ? BoneColliderMath.ScaledSize(def).Length() * 0.5f : 0f) + 0.015f;
        // Facing arrow.
        _view.Line(_overlay, pose.Center + (n * r).ToDouble(), pose.Center + (n * (r + 0.1f)).ToDouble(), color, 5, 3f);
        if (plate.CoverageDegrees >= 179.9f)
        {
            Vector3 a = Vector3.Normalize(Vector3.Cross(n, MathF.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
            _view.Circle(_overlay, pose.Center, a, Vector3.Cross(n, a), r, color, 16, 2.5f);
            return;
        }
        Vector3 u = Vector3.Normalize(Vector3.Cross(n, MathF.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        Vector3 v = Vector3.Cross(n, u);
        float c = plate.CoverageDegrees * MathF.PI / 180f;
        _view.Circle(_overlay, pose.Center + (n * (r * MathF.Cos(c))).ToDouble(), u, v, r * MathF.Sin(c), color, 18, 3f);
    }

    // =====================================================================================================
    // Panel
    // =====================================================================================================

    private void RefreshUi()
    {
        _uiDirty = false;
        SetText(_status, _statusText);
        SetText(_protoLabel, _view.PreviewPrototype.Length > 0 ? _view.PreviewPrototype : "(none)");
        SetText(_profileLabel, _working.ID + (_dirty ? " *" : ""));
        SetText(_presetLabel, ArmorAuthoring.Presets[_presetIndex]);
        var body = SelectedBody;
        SetText(_boneLabel, body != null ? $"{body.Bone} ({body.Zone})" : "(click a collider)");
        if (_pieceMode)
            SetText(_plateLabel, CurrentPanel is { } pn ? $"panel {_panel + 1}/{Piece.Panels.Count} {pn.Name}" : $"panel -/{(HasPiece ? Piece.Panels.Count : 0)}");
        else
            SetText(_plateLabel, CurrentPlate is { } p ? $"{_plate + 1}/{_working.Plates.Count} {p.Name}" : $"- /{_working.Plates.Count}");
        SetText(_propLabel, _propIndex >= 0 && _propIndex < _props.Count ? _props[_propIndex].Name : "-");
        SetText(_valueLabel, _propIndex >= 0 && _propIndex < _props.Count ? _props[_propIndex].Show() : "-");
        if (CurrentPlate is { } cp)
        {
            SetText(_layerLabel, cp.Layers.Count > 0 ? $"Layer {Math.Clamp(_layer, 0, cp.Layers.Count - 1) + 1}/{cp.Layers.Count}" : "No layers");
            SetText(_layerValue, CurrentLayer is { } l ? $"{l.Material.Id} {l.ThicknessMm:0.##} mm" : "-");
            var collider = cp.Bone.Length > 0 ? _colliders?.Find(cp.Bone) : _colliders?.Bodies.FirstOrDefault(b => cp.Zones.Contains(b.Zone));
            float mass = cp is ArmorPanelDefinition panelDef ? ArmorPieceAuthoring.PanelMassKg(panelDef, _damage.Material)
                : ArmorAuthoring.PlateMassKg(cp, collider, _damage.Material);
            SetText(_summaryLabel, $"{string.Join(" / ", cp.Layers.Select(x => $"{x.Material.Id} {x.ThicknessMm:0.##}"))}\n{cp.TotalThicknessMm:0.#} mm, ~{mass:0.00} kg");
        }
        else
        {
            SetText(_layerLabel, "-");
            SetText(_layerValue, "-");
            SetText(_summaryLabel, "No plate selected.");
        }
        SetText(_weaponLabel, _weapons.Count > 0 ? _weapons[_weaponIndex] : "(no ammo)");
        SetText(_resultLabel, _resultText);
        SetText(_stepButton, _coarse ? "coarse" : "fine");
        RefreshPieceUi();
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
