using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.YAML;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The Collider Editor's shape-list mode: static (non-skeletal) meshes and props get a list of box / sphere / capsule /
/// cylinder shapes placed in the entity's frame (a <see cref="ColliderSetPrototype"/>, built into one Bepu compound at
/// runtime). The selected shape is edited with the map editor's <see cref="TransformGizmo"/> (move, rotate, scale) or with
/// the property rows; Save writes <c>Assets/Prototypes/ColliderSets/&lt;id&gt;.yml</c> and points the entity's prototype at it
/// with a <c>ColliderSet</c> component. Skeletal prototypes open in the bone-collider mode as before; the Mode button switches.
/// </summary>
public sealed partial class ColliderEditorSystem
{
    private bool _shapeMode;
    private bool? _modeOverride;
    private ColliderSetPrototype _set = new();
    private readonly List<string> _setIds = new();
    private int _setIndex;
    private int _shape = -1, _shapeHovered = -1;
    private Entity _modeButton, _spaceButton, _addButton;

    /// <summary>The gizmo the selected shape is edited with (tests and tools).</summary>
    public TransformGizmo Gizmo { get; } = new() { ShowScale = true, Local = true, MoveSnap = 0.01f, RotateSnapDegrees = 5f, ScaleSnap = 0.05f };

    public bool ShapeMode => _shapeMode;
    /// <summary>The shape list being edited (shape mode).</summary>
    public ColliderSetPrototype WorkingSet => _set;
    public int SelectedShape => _shape;

    private Vector3D<double> EyePosition => _view.Camera.IsAlive()
        ? _view.Camera.Get<TransformComponent>().Position : _view.Focus;

    /// <summary>Opens the shape list for <paramref name="id"/> when it is a static mesh (or the Mode button asked for it). False keeps the bone mode.</summary>
    private bool LoadShapesFor(string id)
    {
        string? existing = _view.PrototypeComponentField(id, ColliderSetAuthoring.ComponentName, "set");
        bool skeletal = _view.PrototypeRagdollProfile(id) != null;
        bool shapes = _modeOverride ?? (existing != null || !skeletal);
        if (!shapes) return false;

        _shapeMode = true;
        _rigReady = false;
        _selected = -1;
        RefreshSetList(existing ?? id + "Colliders");
        LoadSet(existing ?? id + "Colliders");
        return true;
    }

    private void RefreshSetList(string? include)
    {
        _setIds.Clear();
        _setIds.AddRange(Proto.EnumeratePrototypes<ColliderSetPrototype>().Select(p => p.ID));
        if (include != null && !_setIds.Contains(include)) _setIds.Add(include);
        _setIds.Sort(StringComparer.OrdinalIgnoreCase);
    }

    private void LoadSet(string id)
    {
        var saved = Proto.TryIndex<ColliderSetPrototype>(id);
        _set = saved != null ? ColliderSetAuthoring.Clone(saved) : new ColliderSetPrototype { ID = id, Entity = _view.PreviewPrototype };
        _setIndex = Math.Max(0, _setIds.IndexOf(id));
        _dirty = false;
        SetText(_profileInput, id);
        SelectShape(_set.Colliders.Count > 0 ? 0 : -1);
        SetStatus(saved != null ? $"Collider set '{id}': {_set.Colliders.Count} shapes."
                                : $"'{id}' is new: press Add shape, then drag the gizmo.");
    }

    private void SelectShape(int index)
    {
        _shape = index >= 0 && index < _set.Colliders.Count ? index : -1;
        RebuildShapeProps();
        _uiDirty = true;
    }

    private bool HandleShapes(string action, string text)
    {
        switch (action)
        {
            case "col:mode":
                _modeOverride = !_shapeMode;
                if (_view.PreviewPrototype.Length > 0) LoadPrototype(_view.PreviewPrototype);
                return true;
            case "col:gizmo-space":
                Gizmo.Local = !Gizmo.Local;
                return true;
            case "col:proto-prev":
            case "col:proto-next":
                _modeOverride = null;
                return false;
        }
        if (!_shapeMode) return false;

        switch (action)
        {
            case "col:profile-prev":
            case "col:profile-next":
                if (_setIds.Count == 0) return true;
                _setIndex = (_setIndex + (action.EndsWith("next") ? 1 : -1) + _setIds.Count) % _setIds.Count;
                LoadSet(_setIds[_setIndex]);
                return true;
            case "col:revert":
                LoadSet(_set.ID);
                return true;
            case "col:body-prev":
            case "col:body-next":
                if (_set.Colliders.Count > 0)
                    SelectShape(((_shape < 0 ? 0 : _shape) + (action.EndsWith("next") ? 1 : -1) + _set.Colliders.Count) % _set.Colliders.Count);
                return true;
            case "col:body-add":
                AddShape();
                return true;
            case "col:shape-dup":
                if (_shape >= 0)
                {
                    var copy = RagdollAuthoring.Clone(_set.Colliders[_shape]);
                    copy.Offset += new Vector3(0.1f, 0f, 0f);
                    _set.Colliders.Add(copy);
                    SelectShape(_set.Colliders.Count - 1);
                    _dirty = true;
                    SetStatus($"Duplicated shape {_shape}.");
                }
                return true;
            case "col:body-remove":
                if (_shape < 0) return true;
                _set.Colliders.RemoveAt(_shape);
                SelectShape(Math.Min(_shape, _set.Colliders.Count - 1));
                _dirty = true;
                SetStatus("Removed the shape.");
                return true;
            case "col:save":
                SaveShapes((text.Length > 0 ? text : GetText(_profileInput)).Trim());
                return true;
            case "col:autofit":
            case "col:bone-prev":
            case "col:bone-next":
            case "col:bone-pick":
                SetStatus("Auto-fit and bones belong to the skeleton mode; add shapes with Add shape.");
                return true;
            case "col:sim-limp":
            case "col:sim-active":
            case "col:sim-poke":
            case "col:sim-reset":
                SetStatus("Ragdoll tests belong to the skeleton mode.");
                return true;
        }
        return false;
    }

    /// <summary>Adds a box of 0.5 m at the entity origin (the Shape property turns it into a sphere, capsule or cylinder).</summary>
    public void AddShape(ColliderShapeKind kind = ColliderShapeKind.Box)
    {
        var def = new BoneColliderDefinition
        {
            Shape = kind,
            Size = new Vector3(0.5f),
            Radius = 0.25f,
            Length = 0.5f,
            MassFraction = 1f,
            Offset = _set.Colliders.Count == 0 ? Vector3.Zero : new Vector3(0.1f * _set.Colliders.Count, 0f, 0f)
        };
        _set.Colliders.Add(def);
        SelectShape(_set.Colliders.Count - 1);
        _dirty = true;
        SetStatus($"Added a {kind}: drag the gizmo to place it.");
    }

    private void SaveShapes(string id)
    {
        if (!PrototypeFileWriter.IsValidId(id)) { SetStatus("Set ids may use letters, digits, '_', '-' and '.'."); return; }
        _set.ID = id;
        if (!_set.Entity.IsValid) _set.Entity = _view.PreviewPrototype;
        try
        {
            string path = ColliderSetAuthoring.Save(_set);
            Proto.RegisterDataPrototype(ColliderSetAuthoring.Clone(_set));
            string linked = string.Empty;
            try
            {
                ColliderSetAuthoring.SetOnEntity(_view.PreviewPrototype, id, out _);
                linked = $" and linked it on '{_view.PreviewPrototype}'";
            }
            catch (Exception ex) { linked = $" (not linked on the entity: {ex.Message})"; }
            RefreshSetList(id);
            _setIndex = Math.Max(0, _setIds.IndexOf(id));
            _dirty = false;
            SetText(_profileInput, id);
            SetStatus($"Saved '{id}' ({_set.Colliders.Count} shapes) to {path}{linked}.");
        }
        catch (Exception ex)
        {
            LogError($"Saving collider set '{id}' failed: {ex.Message}");
            SetStatus($"Save failed: {ex.Message}");
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // Properties
    // ---------------------------------------------------------------------------------------------------------

    private void RebuildShapeProps()
    {
        _props.Clear();
        if (_shape >= 0 && _shape < _set.Colliders.Count)
        {
            var b = _set.Colliders[_shape];
            AddShapeProps(b, includeZone: false);
            _props.Add(new Prop("Mass share", () => $"{b.MassFraction:0.000}", d => b.MassFraction = MathF.Max(0f, b.MassFraction + d * FractionStep)));
        }
        _props.Add(new Prop("Total mass", () => $"{_set.Mass:0.0} kg", d => _set.Mass = MathF.Max(0.1f, _set.Mass + d * (_coarse ? 10f : 1f))));
        _props.Add(new Prop("Friction", () => $"{_set.Friction:0.00}", d => _set.Friction = Math.Clamp(_set.Friction + d * 0.05f, 0f, 2f)));
        _propIndex = Math.Clamp(_propIndex, 0, _props.Count - 1);
        _uiDirty = true;
    }

    private void RefreshShapesUi()
    {
        SetText(_status, _statusText);
        SetText(_protoLabel, _view.PreviewPrototype.Length > 0 ? _view.PreviewPrototype : "(none)");
        SetText(_profileLabel, _set.ID + (_dirty ? " *" : ""));
        SetText(_boneLabel, "Shape list (static mesh)");
        SetText(_bodyLabel, _shape >= 0 ? $"{_shape + 1}/{_set.Colliders.Count}  {_set.Colliders[_shape].Shape}" : $"- /{_set.Colliders.Count}");
        SetText(_propLabel, _propIndex >= 0 && _propIndex < _props.Count ? _props[_propIndex].Name : "-");
        SetText(_valueLabel, _propIndex >= 0 && _propIndex < _props.Count ? _props[_propIndex].Show() : "-");
        SetText(_stepButton, _coarse ? "coarse" : "fine");
        SetText(_modeButton, "Mode: shapes");
        SetText(_spaceButton, Gizmo.Local ? "Axes: shape" : "Axes: world");
        SetText(_addButton, "Add shape");
        SetText(_selectedLabel, _shape >= 0
            ? $"{_set.Colliders[_shape].Shape}  offset {_set.Colliders[_shape].Offset.X:0.00} {_set.Colliders[_shape].Offset.Y:0.00} {_set.Colliders[_shape].Offset.Z:0.00}"
            : "No shape selected.");
    }

    // ---------------------------------------------------------------------------------------------------------
    // Viewport
    // ---------------------------------------------------------------------------------------------------------

    private ColliderPose ShapePose(BoneColliderDefinition def, out Matrix4X4<double> entityWorld)
    {
        entityWorld = _view.Preview.IsAlive() && _view.Preview.Has<TransformComponent>()
            ? SkeletonHierarchy.ComputeWorldMatrix(_view.Preview) : Matrix4X4<double>.Identity;
        return BoneColliderMath.GetWorldPose(entityWorld, def);
    }

    private void UpdateShapes()
    {
        _view.UpdateCamera(blockMouse: Gizmo.Dragging);
        foreach (var marker in _boneMarkers)
            if (marker.IsAlive()) marker.Get<WidgetComponent>().Visible = false;

        _shapeHovered = -1;
        bool uiBlocked = Input.IsMouseCapturedByUi;
        bool gizmoBusy = false;

        if (_shape >= 0 && _shape < _set.Colliders.Count)
        {
            var def = _set.Colliders[_shape];
            var pose = ShapePose(def, out var world);
            var pos = pose.Center;
            var rot = pose.Rotation;
            var scale = def.Scale;
            if (Gizmo.Update(ref pos, ref rot, ref scale, EyePosition, !uiBlocked))
            {
                ApplyGizmo(def, world, pos, rot, scale);
                _dirty = true;
                _uiDirty = true;
            }
            gizmoBusy = Gizmo.Dragging || Gizmo.Hover != TransformGizmo.Handle.None;
        }

        if (!uiBlocked && !gizmoBusy && EditorViewport.TryMouseRay(out var origin, out var dir))
        {
            float best = float.MaxValue;
            for (int i = 0; i < _set.Colliders.Count; i++)
            {
                var pose = ShapePose(_set.Colliders[i], out _);
                if (BoneColliderMath.Raycast(_set.Colliders[i], pose, origin, dir, 1000f, out var hit) && hit.Distance < best)
                {
                    best = hit.Distance;
                    _shapeHovered = i;
                }
            }
            if (_shapeHovered >= 0 && Input.IsMouseButtonPressed(MouseButton.Left)) SelectShape(_shapeHovered);
        }

        DrawShapes();
        if (_uiDirty) RefreshUi();
    }

    /// <summary>Turns the gizmo's world pose back into the shape's entity-frame offset, rotation and scale.</summary>
    public static void ApplyGizmo(BoneColliderDefinition def, in Matrix4X4<double> entityWorld, Vector3D<double> worldPos, Quaternion worldRot, Vector3 scale)
    {
        Quaternion entityRot = BoneColliderMath.ExtractRotation(entityWorld);
        Quaternion inv = Quaternion.Inverse(entityRot);
        def.Offset = Vector3.Transform((worldPos - entityWorld.GetTranslation()).ToFloat(), inv);
        def.Rotation = Quaternion.Normalize(Quaternion.Concatenate(worldRot, inv));
        def.Scale = scale;
    }

    private void DrawShapes()
    {
        if (!_overlay.IsAlive()) return;
        _view.BeginDots(_overlay);
        for (int i = 0; i < _set.Colliders.Count; i++)
        {
            var pose = ShapePose(_set.Colliders[i], out _);
            bool selected = i == _shape;
            _view.Collider(_overlay, _set.Colliders[i], pose, selected ? SelectedColor : i == _shapeHovered ? HoverColor : ColliderColor, selected || i == _shapeHovered);
        }
        if (_shape >= 0 && _shape < _set.Colliders.Count)
        {
            var pose = ShapePose(_set.Colliders[_shape], out _);
            Gizmo.Draw(_view.Pen, pose.Center, pose.Rotation, EyePosition);
        }
        _view.EndDots();
    }
}
