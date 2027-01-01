using Asswipe.Shared.Editor;
using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Hands;
using Asswipe.Systems.IK;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Studio editor ("HandPoseEditor") for authoring definite & procedural FABRIK hand positions (<see cref="HandPositionPrototype"/>).
/// Supports live 3D TransformGizmo dragging for target & elbow pole, live CursorPlane / Camera / OppositeHand / Aim procedural
/// previews, hand/socket/anchor switching, and direct saving to Assets/Prototypes/Poses/HandPositions.yml.
/// </summary>
public sealed class HandPoseEditorSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private SinglePlayerSystem _singlePlayer = default!;

    public const string ScreenId = "HandPoseEditor";
    private static readonly Vector3D<double> StageOrigin = new(0.0, 5200.0, 0.0);

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -59;

    private static readonly string[] AnchorOptions = ["chest", "head", "hips", ""];
    private static readonly string[] SocketOptions = ["Palm", "Fingers", ""];

    private EditorViewport _view = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null, _preview = Entity.Null;
    private Entity _statusLabel, _idLabel, _modeBtn, _ruleBtn, _handBtn, _anchorBtn, _socketBtn, _rotBtn, _rigidBtn, _poleBtn, _editPoleBtn, _paramLabel;
    private readonly Entity[] _poseSlots = new Entity[10];
    private readonly List<HandPositionPrototype> _catalog = new();
    private readonly Queue<string> _pending = new();

    private int _selectedIdx = -1;
    private int _pageOffset;
    private HandPositionPrototype _working = new() { ID = "Hand_Custom_R" };
    private bool _editingPole;
    private string _statusText = "Drag the 3D gizmo to author a Definite or Procedural FABRIK hand position.";
    private bool _uiDirty = true;

    public TransformGizmo Gizmo { get; } = new() { ShowScale = false, Local = false, MoveSnap = 0.01f, RotateSnapDegrees = 5f };

    private readonly UnsavedGuard _leaveGuard = new();

    private EditorUndo? _edits;
    /// <summary>What Ctrl+Z takes back.</summary>
    public EditorUndo Edits => _edits ??= new EditorUndo(() => [_catalog], PutBack, SetStatus);

    private void PutBack(object?[] was)
    {
        _catalog.Clear();
        _catalog.AddRange((List<HandPositionPrototype>)was[0]!);
        _selectedIdx = Math.Min(_selectedIdx, _catalog.Count - 1);
        if (_selectedIdx >= 0) _working = _catalog[_selectedIdx].Clone();
        if (!_working.Pole.HasValue) _editingPole = false;
        RegisterWorkingInProto();
        _uiDirty = true;
    }

    [Event]
    public void OnLeaving(ref UiScreenLeavingEvent ev)
    {
        if (ev.Cancelled || ev.From != ScreenId || !_leaveGuard.Holds(Edits.Changed)) return;
        ev.Cancelled = true;
        SetStatus(UnsavedGuard.Message);
    }

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, StageOrigin, "EditorOverlayDot") { MaxDistance = 8f };
    }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (_screens.CurrentScreen != ScreenId) return;
        if (!ev.Widget.IsAlive() || !ev.Widget.Has<WidgetClickActionComponent>()) return;
        string? action = ev.Widget.Get<WidgetClickActionComponent>().Action;
        if (string.IsNullOrEmpty(action) || !action.StartsWith("handpose:", StringComparison.Ordinal)) return;
        _pending.Enqueue(action);
    }

    public override void Update(float deltaTime)
    {
        if (_screens.CurrentScreen != ScreenId || !_screens.CurrentRoot.IsAlive())
        {
            if (_root != Entity.Null) Detach();
            _pending.Clear();
            return;
        }

        if (_root != _screens.CurrentRoot) Attach(_screens.CurrentRoot);

        while (_pending.Count > 0) HandleAction(_pending.Dequeue());

        _view.UpdateCamera(blockMouse: Gizmo.Dragging);
        SyncPreviewComponent();
        HandleInput();
        if (_root != Entity.Null && _catalog.Count > 0) Edits.Update(busy: Gizmo.Dragging);
        DrawOverlay();
        if (_uiDirty) RefreshUi();
    }

    private void Attach(Entity root)
    {
        _root = _view.Screen = root;
        _overlay = Proto.FindWidget(root, "Overlay");
        _statusLabel = Proto.FindWidget(root, "StatusLabel");
        _idLabel = Proto.FindWidget(root, "PoseIdLabel");
        _modeBtn = Proto.FindWidget(root, "ModeButton");
        _ruleBtn = Proto.FindWidget(root, "RuleButton");
        _handBtn = Proto.FindWidget(root, "HandButton");
        _anchorBtn = Proto.FindWidget(root, "AnchorButton");
        _socketBtn = Proto.FindWidget(root, "SocketButton");
        _rotBtn = Proto.FindWidget(root, "RotButton");
        _rigidBtn = Proto.FindWidget(root, "RigidButton");
        _poleBtn = Proto.FindWidget(root, "PoleButton");
        _editPoleBtn = Proto.FindWidget(root, "EditPoleButton");
        _paramLabel = Proto.FindWidget(root, "ParamLabel");
        for (int i = 0; i < _poseSlots.Length; i++)
            _poseSlots[i] = Proto.FindWidget(root, $"HandSlot{i}");

        _singlePlayer.Leave();
        _view.PlaceStage(StageOrigin);
        _view.EnsureCamera();
        _view.Distance = 1.65f;
        _view.Pitch = 0.14f;
        _view.Yaw = 0.45f;
        _view.FocusOffset = new Vector3(0f, 1.25f, 0.10f);

        SpawnPreviewRig();
        ReloadCatalog();
        Edits.Reset();
        if (_catalog.Count > 0) SelectPose(0);
        _uiDirty = true;
    }

    private void Detach()
    {
        if (_preview.IsAlive()) DespawnEntity(_preview);
        _preview = Entity.Null;
        _view.Close();
        _root = _overlay = Entity.Null;
        Array.Clear(_poseSlots);
    }

    private void SpawnPreviewRig()
    {
        if (_preview.IsAlive()) DespawnEntity(_preview);
        if (!Proto.HasEntityPrototype("PlayerEntity")) return;
        _preview = Proto.SpawnFromPrototype("PlayerEntity");
        if (!_preview.IsAlive()) return;
        if (_preview.Has<TransformComponent>())
        {
            ref var t = ref _preview.Get<TransformComponent>();
            t.Position = StageOrigin;
            t.Rotation = Quaternion.Identity;
            t.WorldMatrix = t.LocalMatrix;
        }
        if (_preview.Has<CombatMovementComponent>())
            _preview.Get<CombatMovementComponent>().PlayerControlled = false;
        if (!_preview.Has<HandPositionComponent>())
            AddComponent(_preview, new HandPositionComponent());
    }

    private void ReloadCatalog()
    {
        _catalog.Clear();
        foreach (var p in Proto.EnumeratePrototypes<HandPositionPrototype>().OrderBy(x => x.ID, StringComparer.OrdinalIgnoreCase))
            _catalog.Add(p.Clone());
        if (_catalog.Count == 0)
            _catalog.Add(new HandPositionPrototype { ID = "Hand_Custom_R" });
    }

    private void SelectPose(int idx)
    {
        if (idx < 0 || idx >= _catalog.Count) return;
        _selectedIdx = idx;
        _working = _catalog[idx].Clone();
        _editingPole = false;
        RegisterWorkingInProto();
        SetStatus($"Loaded '{_working.ID}' ({_working.Mode}" + (_working.Mode == HandPositionMode.Procedural ? $" / {_working.Rule}" : "") + ").");
    }

    private void RegisterWorkingInProto()
    {
        if (!Proto._dataPrototypes.TryGetValue(typeof(HandPositionPrototype), out var dict))
        {
            dict = new Dictionary<string, Asswipe.Shared.YAML.IPrototype>();
            Proto._dataPrototypes[typeof(HandPositionPrototype)] = dict;
        }
        dict[_working.ID] = _working.Clone();
        if (_selectedIdx >= 0 && _selectedIdx < _catalog.Count)
            _catalog[_selectedIdx] = _working.Clone();
    }

    private void SyncPreviewComponent()
    {
        if (!_preview.IsAlive()) return;
        if (!_preview.Has<HandPositionComponent>()) AddComponent(_preview, new HandPositionComponent());
        ref var comp = ref _preview.Get<HandPositionComponent>();
        comp.Enabled = true;
        bool isLeft = string.Equals(_working.HandBone, "hand.L", StringComparison.OrdinalIgnoreCase);
        comp.LeftId = isLeft ? _working.ID : string.Empty;
        comp.RightId = isLeft ? string.Empty : _working.ID;
        comp.LeftWeight = isLeft ? 1f : 0f;
        comp.RightWeight = isLeft ? 0f : 1f;
        RegisterWorkingInProto();
    }

    private void GetReferenceFrame(out Vector3D<double> refPos, out Quaternion refRot)
    {
        refPos = StageOrigin;
        refRot = Quaternion.Identity;
        if (!_preview.IsAlive()) return;
        if (!string.IsNullOrEmpty(_working.AnchorBone) && HolsterSystem.TryBone(_preview, _working.AnchorBone, out var bone))
        {
            refPos = SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation();
            refRot = FABRIKSolverSystem.ComputeWorldRotation(bone);
        }
        else if (_preview.Has<TransformComponent>())
        {
            var t = _preview.Get<TransformComponent>();
            refPos = t.Position;
            refRot = Quaternion.Normalize(t.Rotation);
        }
    }

    private void HandleInput()
    {
        if (!Input.IsKeyboardCapturedByUi)
        {
            if (Input.IsKeyPressedRaw(Key.Escape)) { _screens.Leave("EditorSelector"); return; }
            if (Input.IsKeyPressedRaw(Key.M)) HandleAction("handpose:mode");
            else if (Input.IsKeyPressedRaw(Key.R)) HandleAction("handpose:rule");
            else if (Input.IsKeyPressedRaw(Key.H)) HandleAction("handpose:hand");
            else if (Input.IsKeyPressedRaw(Key.P)) HandleAction("handpose:edit-pole");
        }

        if (!_preview.IsAlive() || !_view.Camera.IsAlive()) return;
        var eye = _view.Camera.Get<TransformComponent>().Position;

        if (_editingPole && _working.Pole is { } pole)
        {
            Vector3D<double> poleW = StageOrigin + pole.ToDouble();
            Quaternion q = Quaternion.Identity;
            Vector3 s = Vector3.One;
            if (Gizmo.Update(ref poleW, ref q, ref s, eye, !Input.IsMouseCapturedByUi))
            {
                _working.Pole = (poleW - StageOrigin).ToFloat();
                _uiDirty = true;
            }
            return;
        }

        // In CursorPlane procedural mode, moving the cursor over the viewport previews cursor-following live!
        // Still allow gizmo editing of the base offset/rotation in all other modes (and when not dragging in CursorPlane).
        GetReferenceFrame(out var refPos, out var refRot);
        Vector3D<double> worldPos = refPos + Vector3.Transform(_working.Position, refRot).ToDouble();
        Quaternion worldRot = Quaternion.Normalize(Quaternion.Concatenate(MapMath.Euler(_working.RotationDegrees), refRot));
        Vector3 scl = Vector3.One;

        if (Gizmo.Update(ref worldPos, ref worldRot, ref scl, eye, !Input.IsMouseCapturedByUi))
        {
            Quaternion invRef = Quaternion.Inverse(refRot);
            _working.Position = Vector3.Transform((worldPos - refPos).ToFloat(), invRef);
            Quaternion localRot = Quaternion.Normalize(Quaternion.Concatenate(worldRot, invRef));
            _working.RotationDegrees = QuaternionExtensions.ToEulerZYX(localRot) * (180f / MathF.PI);
            _uiDirty = true;
        }
    }

    private void DrawOverlay()
    {
        if (!_overlay.IsAlive() || !_view.Camera.IsAlive() || !_preview.IsAlive()) return;
        _view.BeginDots(_overlay);

        var eye = _view.Camera.Get<TransformComponent>().Position;
        GetReferenceFrame(out var refPos, out var refRot);
        Vector3D<double> targetW = refPos + Vector3.Transform(_working.Position, refRot).ToDouble();
        Quaternion targetR = Quaternion.Normalize(Quaternion.Concatenate(MapMath.Euler(_working.RotationDegrees), refRot));

        // Draw anchor -> target vector
        _view.Pen.Point(refPos, new Vector4(0.4f, 0.85f, 1f, 0.9f), 7f);
        _view.Pen.Line(refPos, targetW, new Vector4(0.4f, 0.85f, 1f, 0.55f), 1.5f);
        _view.Pen.Point(targetW, new Vector4(1f, 0.85f, 0.2f, 1f), 10f);

        // Draw optional elbow pole
        if (_working.Pole is { } pole)
        {
            Vector3D<double> poleW = StageOrigin + pole.ToDouble();
            _view.Pen.Point(poleW, new Vector4(0.95f, 0.35f, 0.95f, 1f), 9f);
            _view.Pen.Line(targetW, poleW, new Vector4(0.95f, 0.35f, 0.95f, 0.45f), 1.5f);
            if (_editingPole)
                Gizmo.Draw(_view.Pen, poleW, Quaternion.Identity, eye);
        }

        if (!_editingPole)
            Gizmo.Draw(_view.Pen, targetW, targetR, eye);

        _view.EndDots();
    }

    private void HandleAction(string action)
    {
        if (action.StartsWith("handpose:slot:", StringComparison.Ordinal)
            && int.TryParse(action.AsSpan("handpose:slot:".Length), out int slot))
        {
            int idx = _pageOffset + slot;
            if (idx >= 0 && idx < _catalog.Count) SelectPose(idx);
            return;
        }

        switch (action)
        {
            case "handpose:prev":
                _pageOffset = Math.Max(0, _pageOffset - _poseSlots.Length);
                _uiDirty = true;
                break;
            case "handpose:next":
                if (_pageOffset + _poseSlots.Length < _catalog.Count) _pageOffset += _poseSlots.Length;
                _uiDirty = true;
                break;
            case "handpose:new":
            {
                int n = _catalog.Count + 1;
                var fresh = _working.Clone();
                fresh.ID = $"Hand_Custom_{n}";
                _catalog.Add(fresh);
                SelectPose(_catalog.Count - 1);
                break;
            }
            case "handpose:mode":
                _working.Mode = _working.Mode == HandPositionMode.Definite ? HandPositionMode.Procedural : HandPositionMode.Definite;
                SetStatus($"Mode: {_working.Mode}");
                break;
            case "handpose:rule":
                _working.Mode = HandPositionMode.Procedural;
                _working.Rule = (HandProceduralRule)(((int)_working.Rule + 1) % 5);
                SetStatus($"Procedural Rule: {_working.Rule}");
                break;
            case "handpose:hand":
                _working.HandBone = string.Equals(_working.HandBone, "hand.R", StringComparison.OrdinalIgnoreCase) ? "hand.L" : "hand.R";
                SetStatus($"Target Hand: {_working.HandBone}");
                break;
            case "handpose:anchor":
            {
                int i = Array.IndexOf(AnchorOptions, _working.AnchorBone);
                _working.AnchorBone = AnchorOptions[(i + 1) % AnchorOptions.Length];
                SetStatus($"Anchor Bone: {(string.IsNullOrEmpty(_working.AnchorBone) ? "Rig Root" : _working.AnchorBone)}");
                break;
            }
            case "handpose:socket":
            {
                int i = Array.IndexOf(SocketOptions, _working.Socket);
                _working.Socket = SocketOptions[(i + 1) % SocketOptions.Length];
                SetStatus($"Hand Socket: {(string.IsNullOrEmpty(_working.Socket) ? "Wrist" : _working.Socket)}");
                break;
            }
            case "handpose:rot":
                _working.UseRotation = !_working.UseRotation;
                SetStatus($"Use Rotation: {(_working.UseRotation ? "ON" : "OFF")}");
                break;
            case "handpose:rigid":
                _working.RigidGrip = !_working.RigidGrip;
                SetStatus($"Rigid Grip: {(_working.RigidGrip ? "ON" : "OFF")}");
                break;
            case "handpose:pole-toggle":
                if (_working.Pole.HasValue) { _working.Pole = null; _editingPole = false; }
                else _working.Pole = new Vector3(string.Equals(_working.HandBone, "hand.L", StringComparison.OrdinalIgnoreCase) ? -0.36f : 0.36f, 1.05f, 0.05f);
                SetStatus(_working.Pole.HasValue ? "Elbow Pole: ON" : "Elbow Pole: OFF");
                break;
            case "handpose:edit-pole":
                if (!_working.Pole.HasValue) _working.Pole = new Vector3(0.36f, 1.05f, 0.05f);
                _editingPole = !_editingPole;
                SetStatus(_editingPole ? "Gizmo: Editing Elbow Pole" : "Gizmo: Editing Hand Target");
                break;
            case "handpose:reach-up":
                _working.ReachRadius = MathF.Min(0.8f, _working.ReachRadius + 0.04f);
                _working.AimDistance = MathF.Min(0.8f, _working.AimDistance + 0.04f);
                _uiDirty = true;
                break;
            case "handpose:reach-down":
                _working.ReachRadius = MathF.Max(0.10f, _working.ReachRadius - 0.04f);
                _working.AimDistance = MathF.Max(0.15f, _working.AimDistance - 0.04f);
                _uiDirty = true;
                break;
            case "handpose:save":
                SaveAllToYaml();
                break;
            case "handpose:close":
                _screens.Leave("EditorSelector");
                break;
        }
    }

    private void SaveAllToYaml()
    {
        RegisterWorkingInProto();
        string dir = Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Prototypes"))
            ? Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Prototypes", "Poses")
            : Path.Combine(AppContext.BaseDirectory, "Assets", "Prototypes", "Poses");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "HandPositions.yml");
        File.WriteAllText(path, HandPositionPrototype.SerializeList(_catalog));
        Edits.Saved();
        SetStatus($"Saved {_catalog.Count} FABRIK hand positions -> Assets/Prototypes/Poses/HandPositions.yml");
    }

    private void RefreshUi()
    {
        _uiDirty = false;
        SetText(_idLabel, $"POSE: {_working.ID}");
        SetText(_modeBtn, $"Mode: {_working.Mode} (M)");
        SetText(_ruleBtn, $"Rule: {_working.Rule} (R)");
        SetText(_handBtn, $"Hand: {_working.HandBone} (H)");
        SetText(_anchorBtn, $"Anchor: {(string.IsNullOrEmpty(_working.AnchorBone) ? "Root" : _working.AnchorBone)}");
        SetText(_socketBtn, $"Socket: {(string.IsNullOrEmpty(_working.Socket) ? "Wrist" : _working.Socket)}");
        SetText(_rotBtn, $"Rotation: {(_working.UseRotation ? "ON" : "OFF")}");
        SetText(_rigidBtn, $"Rigid Grip: {(_working.RigidGrip ? "ON" : "OFF")}");
        SetText(_poleBtn, $"Pole: {(_working.Pole.HasValue ? "ON" : "OFF")}");
        SetText(_editPoleBtn, _editingPole ? "Gizmo: POLE (P)" : "Gizmo: HAND (P)");
        SetText(_paramLabel, string.Format(CultureInfo.InvariantCulture,
            "Pos: ({0:0.00}, {1:0.00}, {2:0.00})  Rot: ({3:0}, {4:0}, {5:0})  Reach: {6:0.00}m",
            _working.Position.X, _working.Position.Y, _working.Position.Z,
            _working.RotationDegrees.X, _working.RotationDegrees.Y, _working.RotationDegrees.Z,
            _working.Rule == HandProceduralRule.TargetAim ? _working.AimDistance : _working.ReachRadius));
        SetText(_statusLabel, _statusText);

        for (int s = 0; s < _poseSlots.Length; s++)
        {
            var w = _poseSlots[s];
            if (!w.IsAlive()) continue;
            int idx = _pageOffset + s;
            bool show = idx < _catalog.Count;
            if (w.Has<WidgetComponent>()) w.Get<WidgetComponent>().Visible = show;
            if (show)
            {
                var p = _catalog[idx];
                string tag = p.Mode == HandPositionMode.Definite ? "DEF" : "PROC";
                string mark = idx == _selectedIdx ? "> " : "";
                SetText(w, $"{mark}[{tag}] {p.ID}");
            }
        }
    }

    private void SetStatus(string text)
    {
        _statusText = text;
        _uiDirty = true;
        LogInfo(text);
    }

    private static void SetText(Entity w, string text)
    {
        if (w.IsAlive() && w.Has<WidgetTextComponent>()) w.Get<WidgetTextComponent>().Text = text;
    }
}
