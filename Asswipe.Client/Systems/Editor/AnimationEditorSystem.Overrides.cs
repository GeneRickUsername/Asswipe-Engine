using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.UI;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Animation;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Bone overrides and pole vectors (right-hand panel).
///
/// <para>An override is a bone the animator sets by hand: any bone of the rig, added from the bone picker, by clicking
/// its joint in the viewport, or all at once. Its local rotation is turned with the gizmo's rings or typed into the
/// property table. The overrides are the pose's bone entries: they are played on the preview as a working pose
/// (<see cref="WorkingPoseId"/>, registered in the <see cref="PoseCache"/> whenever they change) and they are all that
/// "Save pose" writes for bones, next to the effector chains. Bones that only the IK moves are never saved.</para>
///
/// <para>A pole vector is a point (rig frame, metres) the selected effector chain's middle joint (elbow, knee) bends
/// toward. It solves live in the preview and is saved with the effector, so the bake bends the same way.</para>
/// </summary>
public sealed partial class AnimationEditorSystem
{
    /// <summary>The pose the preview plays: the overrides (and hand shapes), rebuilt when they change. Never saved.</summary>
    public const string WorkingPoseId = "__AnimEditorWorking";

    private const int OverrideRowsPerPage = 12;
    private const float PickRadiusPx = 14f;
    private const float PoleStep = 0.05f;
    private const float DefaultPoleDistance = 0.5f;

    private static readonly Vector4 OverrideJointColor = new(0.95f, 0.45f, 0.85f, 0.95f);
    private static readonly Vector4 PoleColor = new(0.55f, 1.0f, 0.45f, 0.95f);

    private sealed class BoneOverride
    {
        public string Bone = string.Empty;
        /// <summary>Local rotation (relative to the parent bone). Null: the bone keeps its rest rotation.</summary>
        public Quaternion? Rotation;
        public Vector3? Position;
        public Vector3? Scale;
        public float Weight = 1f;
    }

    private readonly List<BoneOverride> _overrides = new();
    private readonly List<Entity> _overrideRows = new();
    private int _selectedOverride = -1;
    private int _overridePage;
    private bool _overridesDirty = true;
    private bool _gizmoOnPole;
    /// <summary>
    /// Turning an override carries the effector chains below that bone with it (their targets, rotations and poles), the
    /// way the bones would follow it without IK. Off: the targets stay where they are and the chains reach back to them.
    /// </summary>
    private bool _chainsFollow = true;
    private string _loadedPoseId = string.Empty;
    private Entity _overrideList = Entity.Null, _overrideInfo = Entity.Null, _overridePageLabel = Entity.Null,
        _poleButton = Entity.Null, _poleGizmoButton = Entity.Null, _followButton = Entity.Null;

    /// <summary>The preview skeleton is built and evaluated (tests).</summary>
    public bool RigReady => _rigReady;
    /// <summary>Overridden bones, in the order they were added (tests, tools).</summary>
    public IEnumerable<string> OverriddenBones => _overrides.Select(o => o.Bone);
    public int OverrideCount => _overrides.Count;
    /// <summary>The selected override's bone, or empty (tests).</summary>
    public string SelectedOverrideBone => HasOverrideSelection() ? _overrides[_selectedOverride].Bone : string.Empty;
    /// <summary>The bone the picker shows (tests).</summary>
    public string PickedBone => _boneNames.Count > 0 ? _boneNames[Math.Clamp(_boneIndex, 0, _boneNames.Count - 1)] : string.Empty;

    private bool HasOverrideSelection() => _selectedOverride >= 0 && _selectedOverride < _overrides.Count;

    private void AttachOverrides(Entity root)
    {
        _overrideList = Proto.FindWidget(root, "OverrideList");
        _overrideInfo = Proto.FindWidget(root, "OverrideInfoLabel");
        _overridePageLabel = Proto.FindWidget(root, "OverridePageLabel");
        _poleButton = Proto.FindWidget(root, "PoleButton");
        _poleGizmoButton = Proto.FindWidget(root, "PoleGizmoButton");
        _followButton = Proto.FindWidget(root, "ChainsFollowButton");
        _overrideRows.Clear();
    }

    private void DetachOverrides()
    {
        _overrideList = _overrideInfo = _overridePageLabel = _poleButton = _poleGizmoButton = _followButton = Entity.Null;
        _overrideRows.Clear();
    }

    // =====================================================================================================
    // Actions
    // =====================================================================================================

    private void HandleOverride(string action, Entity widget)
    {
        switch (action)
        {
            case "anim:override-add":
                AddOverride(PickedBone);
                break;

            case "anim:override-all":
                OverrideAllBones();
                break;

            case "anim:override-select":
                if (widget.IsAlive() && widget.Has<ListRowComponent>())
                    SelectOverride(widget.Get<ListRowComponent>().Index);
                break;

            case "anim:override-remove":
                if (!HasOverrideSelection()) { SetStatus("No override selected."); break; }
                SetStatus($"'{_overrides[_selectedOverride].Bone}' is no longer overridden (it keeps its rest pose).");
                _overrides.RemoveAt(_selectedOverride);
                _selectedOverride = Math.Min(_selectedOverride, _overrides.Count - 1);
                _overridesDirty = true;
                break;

            case "anim:override-clear":
                _overrides.Clear();
                _selectedOverride = -1;
                _overridePage = 0;
                _overridesDirty = true;
                SetStatus("All bone overrides cleared.");
                break;

            case "anim:override-capture":
                if (!HasOverrideSelection()) { SetStatus("No override selected."); break; }
                if (TryLiveLocalRotation(_overrides[_selectedOverride].Bone, out var live))
                {
                    SetOverrideRotation(_overrides[_selectedOverride], live);
                    _overridesDirty = true;
                    SetStatus($"'{_overrides[_selectedOverride].Bone}' takes the rotation it shows now.");
                }
                break;

            case "anim:override-reset":
                if (!HasOverrideSelection()) { SetStatus("No override selected."); break; }
                {
                    var o = _overrides[_selectedOverride];
                    SetOverrideRotation(o, RestLocal(o.Bone)?.Rotation ?? Quaternion.Identity);
                    o.Position = null;
                    o.Scale = null;
                    _overridesDirty = true;
                    SetStatus($"'{o.Bone}' back to its rest rotation (still overridden).");
                }
                break;

            case "anim:override-page-prev":
            case "anim:override-page-next":
            {
                int pages = Math.Max(1, (_overrides.Count + OverrideRowsPerPage - 1) / OverrideRowsPerPage);
                _overridePage = (_overridePage + (action.EndsWith("next") ? 1 : -1) + pages) % pages;
                break;
            }

            case "anim:pole-toggle":
                TogglePole();
                break;

            case "anim:override-follow":
                _chainsFollow = !_chainsFollow;
                SetStatus(_chainsFollow
                    ? "Turning an override carries the effector chains below it (hips turn the whole body)."
                    : "Turning an override leaves the effector targets where they are (the chains reach back to them).");
                break;

            case "anim:pole-gizmo":
                _gizmoOnPole = !_gizmoOnPole;
                SetStatus(_gizmoOnPole ? "The gizmo moves the selected effector's pole vector." : "The gizmo moves the selected effector's target.");
                break;
        }
    }

    /// <summary>Overrides <paramref name="bone"/> (or selects its override), starting from the rotation it shows now.</summary>
    public bool AddOverride(string bone)
    {
        if (!_rigReady || string.IsNullOrEmpty(bone) || !_boneLookup.ContainsKey(bone))
        {
            SetStatus(_rigReady ? $"No bone '{bone}' on the preview." : "The preview skeleton is not ready yet.");
            return false;
        }

        int existing = _overrides.FindIndex(o => o.Bone == bone);
        if (existing >= 0)
        {
            SelectOverride(existing);
            SetStatus($"'{bone}' is already overridden; selected it.");
            return true;
        }

        _overrides.Add(new BoneOverride { Bone = bone, Rotation = TryLiveLocalRotation(bone, out var live) ? live : Quaternion.Identity });
        SelectOverride(_overrides.Count - 1);
        _overridesDirty = true;
        SetStatus($"Overriding '{bone}'. Turn it with the gizmo rings or the property table.");
        return true;
    }

    /// <summary>Overrides every bone of the rig that is not overridden yet, each as it shows now.</summary>
    public int OverrideAllBones()
    {
        if (!_rigReady) { SetStatus("The preview skeleton is not ready yet."); return 0; }
        int added = 0;
        foreach (var bone in _boneNames)
        {
            if (_overrides.Any(o => o.Bone == bone)) continue;
            _overrides.Add(new BoneOverride { Bone = bone, Rotation = TryLiveLocalRotation(bone, out var live) ? live : Quaternion.Identity });
            added++;
        }
        _overridesDirty = true;
        SetStatus($"Overrode {added} more bones ({_overrides.Count} in all). Remove the ones the pose should leave alone.");
        return added;
    }

    /// <summary>Selects an override by its bone (tests).</summary>
    public bool SelectOverride(string bone)
    {
        int i = _overrides.FindIndex(o => o.Bone == bone);
        if (i < 0) return false;
        SelectOverride(i);
        return true;
    }

    private void SelectOverride(int index)
    {
        if (index < 0 || index >= _overrides.Count) return;
        _selectedOverride = index;
        _selected = -1; // one selection at a time: the gizmo and the property table follow it
        _overridePage = index / OverrideRowsPerPage;
        int b = _boneNames.IndexOf(_overrides[index].Bone);
        if (b >= 0) _boneIndex = b;
        _uiDirty = true;
    }

    /// <summary>Sets an override's local rotation from Euler degrees (pitch, yaw, roll), adding the override if needed (tests, console).</summary>
    public bool SetOverrideEuler(string bone, Vector3 degrees)
    {
        if (!_overrides.Any(o => o.Bone == bone) && !AddOverride(bone)) return false;
        var o = _overrides.First(x => x.Bone == bone);
        SetOverrideRotation(o, FromEulerDegrees(degrees));
        _uiDirty = true;
        return true;
    }

    /// <summary>Gives the selected effector a pole vector in the direction its middle joint bends now, or takes it away.</summary>
    private void TogglePole()
    {
        if (!HasSelection() || !_rigReady) { SetStatus("Select an effector to give its chain a pole vector."); return; }
        var e = _effectors[_selected];
        if (e.Pole.HasValue)
        {
            e.Pole = null;
            _gizmoOnPole = false;
            SetStatus($"'{e.Bone}' chain: no pole vector (it bends the way the pose gives it).");
        }
        else
        {
            e.Pole = DefaultPole(e);
            SetStatus($"'{e.Bone}' chain bends toward its pole vector. Move it with the gizmo ('Gizmo on pole') or the table.");
        }
        _chainsDirty = true;
        _uiDirty = true;
    }

    /// <summary>Sets or clears the pole vector of the effector on <paramref name="bone"/> (rig frame, metres; tests, console).</summary>
    public bool SetEffectorPole(string bone, Vector3? pole)
    {
        var e = _effectors.FirstOrDefault(x => x.Bone == bone);
        if (e == null) return false;
        e.Pole = pole;
        _chainsDirty = true;
        _uiDirty = true;
        return true;
    }

    /// <summary>The pole vector of the effector on <paramref name="bone"/> (tests).</summary>
    public Vector3? EffectorPole(string bone) => _effectors.FirstOrDefault(x => x.Bone == bone)?.Pole;

    /// <summary>
    /// A pole <see cref="DefaultPoleDistance"/> out from the chain's middle joint (the effector bone's parent), on the side
    /// it bends to now; straight limbs use the rig's forward.
    /// </summary>
    private Vector3 DefaultPole(Effector e)
    {
        var frame = PoseAuthoring.GetRigFrame(_preview);
        var up = Ancestors(e.Bone);
        string mid = up.Count > 0 ? up[0] : e.Bone;
        string top = up.Count > 1 ? up[1] : mid;
        Vector3 m = frame.ToLocal(BoneWorldPosition(mid));
        Vector3 a = frame.ToLocal(BoneWorldPosition(top));
        Vector3 b = frame.ToLocal(BoneWorldPosition(e.Bone));
        Vector3 bend = m - Asswipe.Shared.Extensions.FabrikSolver.ClosestOnSegment(m, a, b);
        if (bend.LengthSquared() < 1e-6f) bend = Vector3.UnitZ;
        return m + Vector3.Normalize(bend) * DefaultPoleDistance;
    }

    // =====================================================================================================
    // Working pose (what the preview plays)
    // =====================================================================================================

    private IEnumerable<PoseBoneEntry> OverrideEntries() => _overrides
        .Where(o => o.Rotation.HasValue || o.Position.HasValue || o.Scale.HasValue)
        .Select(o => new PoseBoneEntry { Bone = o.Bone, Rotation = o.Rotation, Position = o.Position, Scale = o.Scale, Weight = o.Weight });

    private void LoadOverridesFrom(PosePrototype pose)
    {
        _overrides.Clear();
        foreach (var b in pose.Bones)
        {
            if (b == null || string.IsNullOrEmpty(b.Bone) || _overrides.Any(o => o.Bone == b.Bone)) continue;
            _overrides.Add(new BoneOverride
            {
                Bone = b.Bone,
                Rotation = b.Rotation is { } r && r.LengthSquared() > 1e-8f ? Quaternion.Normalize(r) : null,
                Position = b.Position,
                Scale = b.Scale,
                Weight = b.Weight
            });
        }
        _selectedOverride = -1;
        _overridePage = 0;
        _overridesDirty = true;
    }

    /// <summary>Registers the overrides (and hand shapes) as <see cref="WorkingPoseId"/> and plays it on the preview.</summary>
    private void RebuildWorkingPose()
    {
        _overridesDirty = false;
        if (!SkeletonHierarchy.IsAlive(_preview) || !_preview.Has<AnimationComponent>()) return;

        var proto = new PosePrototype
        {
            ID = WorkingPoseId,
            Skeleton = _previewPrototype,
            BlendDuration = 0.01f,
            HandL = _handL,
            HandR = _handR
        };
        proto.Bones.AddRange(OverrideEntries());
        _poses.Register(proto);

        ref var anim = ref _preview.Get<AnimationComponent>();
        anim.CurrentPose = WorkingPoseId;
        anim.TargetPose = default;
        anim.BlendAlpha = 0f;
        _uiDirty = true;
    }

    private BonePoseSample? RestLocal(string bone)
    {
        var rest = SkeletonHierarchy.IsAlive(_preview) ? _evaluation.GetRestPose(_preview) : null;
        return rest != null && rest.TryGetValue(bone, out var sample) ? sample : null;
    }

    /// <summary>The bone's local rotation as the preview shows it now (base pose and IK).</summary>
    private bool TryLiveLocalRotation(string bone, out Quaternion rotation)
    {
        rotation = Quaternion.Identity;
        if (!_boneLookup.TryGetValue(bone, out var entity) || !SkeletonHierarchy.IsAlive(entity) || !entity.Has<TransformComponent>()) return false;
        var r = entity.Get<TransformComponent>().Rotation;
        rotation = r.LengthSquared() > 1e-12f ? Quaternion.Normalize(r) : Quaternion.Identity;
        return true;
    }

    private static Quaternion WorldRotationOf(Entity entity)
    {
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

    // =====================================================================================================
    // Gizmo and viewport picking
    // =====================================================================================================

    private bool TryGetOverrideGizmoPose(out Vector3D<double> position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        if (!_rigReady || !HasOverrideSelection()) return false;
        string bone = _overrides[_selectedOverride].Bone;
        if (!_boneLookup.ContainsKey(bone)) return false;
        position = BoneWorldPosition(bone);
        rotation = BoneWorldRotation(bone);
        return true;
    }

    /// <summary>The gizmo's rings turn the selected override's bone (its local rotation follows).</summary>
    private void UpdateOverrideGizmo()
    {
        if (!TryGetOverrideGizmoPose(out var pos, out var rot)) return;
        bool allow = _dragEffector < 0 && !Input.IsMouseCapturedByUi;
        Gizmo.ShowMove = false;
        Gizmo.ShowRotate = true;
        if (!Gizmo.Update(ref pos, ref rot, CameraPosition, allow)) return;
        if (Gizmo.Active is not (TransformGizmo.Handle.RotateX or TransformGizmo.Handle.RotateY or TransformGizmo.Handle.RotateZ)) return;

        var o = _overrides[_selectedOverride];
        if (!_boneLookup.TryGetValue(o.Bone, out var entity)) return;
        Quaternion parentWorld = SkeletonHierarchy.TryGetParent(entity, out var parent) ? WorldRotationOf(parent) : Quaternion.Identity;
        SetOverrideRotation(o, Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Normalize(rot), Quaternion.Inverse(parentWorld))));
        _uiDirty = true;
    }

    /// <summary>
    /// Sets an override's local rotation. With <see cref="_chainsFollow"/>, every effector whose bone hangs below the
    /// overridden bone turns with it about that bone (target, rotation and pole): the effectors are stored in the rig
    /// frame, so without this the IK pulled every limb back to where it was and only the bone itself turned (the hips
    /// tilted while the spine, arms and legs stayed put).
    /// </summary>
    private void SetOverrideRotation(BoneOverride o, Quaternion newLocal)
    {
        newLocal = Quaternion.Normalize(newLocal);
        Quaternion oldLocal = o.Rotation ?? (TryLiveLocalRotation(o.Bone, out var live) ? live : RestLocal(o.Bone)?.Rotation ?? Quaternion.Identity);
        o.Rotation = newLocal;
        _overridesDirty = true;
        if (_chainsFollow) CarryChains(o.Bone, oldLocal, newLocal);
    }

    private void CarryChains(string bone, Quaternion oldLocal, Quaternion newLocal)
    {
        if (!_rigReady || !_boneLookup.TryGetValue(bone, out var entity) || !SkeletonHierarchy.IsAlive(entity)) return;
        Quaternion parentWorld = SkeletonHierarchy.TryGetParent(entity, out var parent) ? WorldRotationOf(parent) : Quaternion.Identity;
        Quaternion oldWorld = Quaternion.Concatenate(Quaternion.Normalize(oldLocal), parentWorld);
        Quaternion newWorld = Quaternion.Concatenate(newLocal, parentWorld);
        Quaternion delta = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(oldWorld), newWorld));
        if (MathF.Abs(delta.W) > 0.9999999f) return;

        var frame = PoseAuthoring.GetRigFrame(_preview);
        // The same turn in the rig frame the effectors are stored in, about the bone's head.
        Quaternion turn = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Concatenate(frame.Rotation, delta), Quaternion.Inverse(frame.Rotation)));
        Vector3 pivot = frame.ToLocal(BoneWorldPosition(bone));
        int moved = 0;
        foreach (var e in _effectors)
        {
            if (e.Bone != bone && !Ancestors(e.Bone).Contains(bone)) continue;
            e.Local = pivot + Vector3.Transform(e.Local - pivot, turn);
            if (e.UseRotation) e.Rotation = Quaternion.Normalize(Quaternion.Concatenate(e.Rotation, turn));
            if (e.Pole is { } pole) e.Pole = pivot + Vector3.Transform(pole - pivot, turn);
            moved++;
        }
        if (moved > 0) _uiDirty = true;
    }

    /// <summary>Whether turning an override carries the chains below it (tests).</summary>
    public bool ChainsFollowOverrides { get => _chainsFollow; set => _chainsFollow = value; }

    /// <summary>The gizmo's arrows move the selected effector's pole vector.</summary>
    private void UpdatePoleGizmo()
    {
        var e = _effectors[_selected];
        if (e.Pole is not { } pole) return;
        var frame = PoseAuthoring.GetRigFrame(_preview);
        var pos = frame.ToWorld(pole);
        var rot = frame.Rotation;
        bool allow = _dragEffector < 0 && !Input.IsMouseCapturedByUi;
        Gizmo.ShowMove = true;
        Gizmo.ShowRotate = false;
        if (!Gizmo.Update(ref pos, ref rot, CameraPosition, allow)) return;
        e.Pole = frame.ToLocal(pos);
        _uiDirty = true;
    }

    /// <summary>A left click on a joint (not on the panels, a marker or the gizmo) picks that bone, selecting its override if it has one.</summary>
    private void UpdateBonePick()
    {
        if (!Input.IsMouseButtonPressed(MouseButton.Left) || Input.IsMouseCapturedByUi) return;
        if (_dragEffector >= 0 || Gizmo.Dragging || Gizmo.Hover != TransformGizmo.Handle.None) return;
        string? bone = BoneUnderMouse();
        if (bone != null) PickBone(bone);
    }

    /// <summary>Picks a bone as if its joint was clicked (tests, console).</summary>
    public void PickBone(string bone)
    {
        int b = _boneNames.IndexOf(bone);
        if (b < 0) return;
        _boneIndex = b;
        int o = _overrides.FindIndex(x => x.Bone == bone);
        if (o >= 0)
        {
            SelectOverride(o);
            SetStatus($"Selected the override on '{bone}'.");
        }
        else
        {
            SetStatus($"Picked '{bone}'. 'Override picked bone' to pose it, or 'Add effector' for an IK target.");
        }
        _uiDirty = true;
    }

    private string? BoneUnderMouse()
    {
        Vector2 viewport = new(Input.FramebufferSize.X, Input.FramebufferSize.Y);
        Vector2 mouse = Input.MousePosition;
        string? best = null;
        float bestDistance = PickRadiusPx;
        foreach (var name in _boneNames)
        {
            if (!TryProject(BoneWorldPosition(name), viewport, out var screen)) continue;
            float d = Vector2.Distance(screen, mouse);
            if (d < bestDistance) { bestDistance = d; best = name; }
        }
        return best;
    }

    // =====================================================================================================
    // Overlay, panel and property table
    // =====================================================================================================

    private void DrawOverrideOverlay(PoseAuthoring.RigFrame frame)
    {
        for (int i = 0; i < _overrides.Count; i++)
        {
            if (!_boneLookup.ContainsKey(_overrides[i].Bone)) continue;
            Pen.Point(BoneWorldPosition(_overrides[i].Bone), i == _selectedOverride ? MarkerSelectedColor : OverrideJointColor, i == _selectedOverride ? 9f : 6f);
        }

        foreach (var e in _effectors)
        {
            if (!e.Enabled || e.Pole is not { } pole) continue;
            var up = Ancestors(e.Bone);
            if (up.Count == 0) continue;
            var p = frame.ToWorld(pole);
            Pen.Line(BoneWorldPosition(up[0]), p, PoleColor, 1.5f);
            Pen.Point(p, PoleColor, 8f);
        }
    }

    private void RefreshOverrideUi()
    {
        SetText(_overrideInfo, _overrides.Count == 0
            ? "No overrides: every bone not moved by a chain keeps its rest pose. Pick a bone (or click a joint) and override it."
            : $"{_overrides.Count} overridden bone{(_overrides.Count == 1 ? "" : "s")}{(_loadedPoseId.Length > 0 ? $" (from '{_loadedPoseId}')" : "")}. Saved with the chains; nothing else.");

        int pages = Math.Max(1, (_overrides.Count + OverrideRowsPerPage - 1) / OverrideRowsPerPage);
        _overridePage = Math.Clamp(_overridePage, 0, pages - 1);
        SetText(_overridePageLabel, $"page {_overridePage + 1} / {pages}");

        bool hasEffector = HasSelection();
        SetText(_poleButton, !hasEffector ? "Pole (pick an effector)" : _effectors[_selected].Pole.HasValue ? "Pole on" : "Pole off");
        SetText(_poleGizmoButton, _gizmoOnPole ? "Gizmo on pole" : "Gizmo on target");
        SetText(_followButton, _chainsFollow ? "Chains follow overrides: on" : "Chains follow overrides: off");

        int first = _overridePage * OverrideRowsPerPage;
        int shown = Math.Clamp(_overrides.Count - first, 0, OverrideRowsPerPage);
        while (_overrideRows.Count < shown && _overrideList.IsAlive())
        {
            Entity row = Proto.SpawnWidget("AnimEditorOverrideRow", parent: _overrideList);
            if (row == Entity.Null) break;
            _overrideRows.Add(row);
        }

        for (int r = 0; r < _overrideRows.Count; r++)
        {
            Entity row = _overrideRows[r];
            if (!row.IsAlive()) continue;
            int i = first + r;
            bool used = r < shown;
            row.Get<WidgetComponent>().Visible = used;
            if (!used) continue;

            var o = _overrides[i];
            ref var listRow = ref row.Get<ListRowComponent>();
            listRow.Index = i;
            listRow.Key = o.Bone;
            listRow.Selected = i == _selectedOverride;
            ref var colors = ref row.Get<WidgetStateColorsComponent>();
            colors.Normal = listRow.Selected ? RowSelected : RowNormal;

            var euler = EulerDegrees(o.Rotation ?? Quaternion.Identity);
            SetText(Proto.FindWidget(row, "OverrideBoneCell"), o.Bone);
            SetText(Proto.FindWidget(row, "OverrideValueCell"), o.Rotation.HasValue ? $"{euler.X:0} {euler.Y:0} {euler.Z:0} deg" : "(rest rotation)");
        }
    }

    /// <summary>Rows for the selected override: its bone and local rotation (pitch, yaw, roll).</summary>
    private void BuildOverrideProps()
    {
        var o = _overrides[_selectedOverride];
        _props.Add(new PropertyTable.Row("Override", () => o.Bone, _ => { }, SetText: t => false));
        foreach (var (axis, unit) in new[] { ("pitch", Vector3.UnitX), ("yaw", Vector3.UnitY), ("roll", Vector3.UnitZ) })
        {
            _props.Add(new PropertyTable.Row($"Local {axis}", () => $"{Vector3.Dot(EulerDegrees(o.Rotation ?? Quaternion.Identity), unit):0.#} deg",
                d => SetOverrideAxis(o, unit, Vector3.Dot(EulerDegrees(o.Rotation ?? Quaternion.Identity), unit) + d * 5f),
                v => SetOverrideAxis(o, unit, v)));
        }
    }

    private void SetOverrideAxis(BoneOverride o, Vector3 axis, float degrees)
    {
        var euler = EulerDegrees(o.Rotation ?? RestLocal(o.Bone)?.Rotation ?? Quaternion.Identity);
        euler += axis * (degrees - Vector3.Dot(euler, axis));
        SetOverrideRotation(o, FromEulerDegrees(euler));
    }

    /// <summary>Pole vector rows for an effector: on/off and its rig-frame position.</summary>
    private void BuildPoleProps(Effector e)
    {
        _props.Add(new PropertyTable.Row("Pole vector", () => e.Pole.HasValue ? "yes (the middle joint bends toward it)" : "no",
            _ => { e.Pole = e.Pole.HasValue ? null : DefaultPole(e); _chainsDirty = true; }));
        if (!e.Pole.HasValue) return;
        foreach (var (axis, unit) in new[] { ("X", Vector3.UnitX), ("Y", Vector3.UnitY), ("Z", Vector3.UnitZ) })
        {
            _props.Add(new PropertyTable.Row($"Pole {axis}", () => $"{Vector3.Dot(e.Pole ?? Vector3.Zero, unit):0.000} m",
                d => { if (e.Pole is { } p) e.Pole = p + unit * (d * PoleStep); },
                v => { if (e.Pole is { } p) e.Pole = p + unit * (v - Vector3.Dot(p, unit)); }));
        }
    }

    private static Quaternion FromEulerDegrees(Vector3 degrees)
    {
        var r = degrees * (MathF.PI / 180f);
        return Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(r.Y, r.X, r.Z));
    }
}
