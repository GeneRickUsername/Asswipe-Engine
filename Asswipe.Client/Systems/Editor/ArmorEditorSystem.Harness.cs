using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Combat;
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

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// KSP-style Modular Armor Harness Builder inside the Armor Editor.
/// <para>
/// Loads the full rigged character, offers a palette of armor shapes and existing ArmorPiece prototypes, snaps a live
/// surface ghost onto any bone collider or onto already-placed armor plates (stacking!), binds every placed piece to the
/// bone it sticks on so it rides that bone dynamically, supports live X-axis symmetry mirroring (swapping .L/.R bones or
/// mirroring offsets on central bones), 3D gizmo fine-tuning, ballistic Test Hit, and saving reusable
/// <see cref="ArmorHarnessPrototype"/> YAML files.
/// </para>
/// </summary>
public sealed partial class ArmorEditorSystem
{
    private static readonly Vector4 HarnessGhostColor = new(0.25f, 0.90f, 1.0f, 0.95f);
    private static readonly Vector4 HarnessMirrorGhostColor = new(0.35f, 0.72f, 1.0f, 0.65f);
    private static readonly Vector4 HarnessSelectedColor = new(1.0f, 0.78f, 0.25f, 1.0f);

    private bool _harnessMode;
    private bool _harnessSymmetry = true;
    private bool _harnessPlaceMode = true;
    private bool _harnessDirty;
    private int _harnessPaletteIndex;
    private int _harnessPartIndex = -1;
    private int _nextSymmetryGroup = 1;

    private ArmorHarnessPrototype _workingHarness = new() { ID = "CustomHarness", Name = "CustomHarness", Skeleton = DefaultPrototype };
    private readonly List<string> _harnessIds = new();
    private readonly List<string> _harnessPalette = new();
    private readonly List<Entity> _harnessEntities = new();
    private readonly List<Entity> _harnessOnly = new();

    private Entity _harnessLabel, _harnessPaletteLabel, _harnessPartLabel, _harnessSymButton, _harnessPlaceButton, _harnessIdInput, _harnessSummary;

    // Live surface-stick hover target for KSP ghost preview
    private bool _harnessHasHover;
    private string _harnessHoverBone = string.Empty;
    private Vector3D<double> _harnessHoverPoint;
    private Vector3 _harnessHoverNormal = Vector3.UnitZ;
    private int _harnessHoverPart = -1;

    public bool HarnessMode => _harnessMode;
    public bool HarnessSymmetry => _harnessSymmetry;
    public bool HarnessPlaceMode => _harnessPlaceMode;
    public ArmorHarnessPrototype WorkingHarness => _workingHarness;
    public int SelectedHarnessPart => _harnessPartIndex;
    public IReadOnlyList<Entity> HarnessEntities => _harnessEntities;

    private void AttachHarness(Entity root)
    {
        _harnessLabel = Proto.FindWidget(root, "HarnessLabel");
        _harnessPaletteLabel = Proto.FindWidget(root, "HarnessPaletteLabel");
        _harnessPartLabel = Proto.FindWidget(root, "HarnessPartLabel");
        _harnessSymButton = Proto.FindWidget(root, "HarnessSymButton");
        _harnessPlaceButton = Proto.FindWidget(root, "HarnessPlaceButton");
        _harnessIdInput = Proto.FindWidget(root, "HarnessIdInput");
        _harnessSummary = Proto.FindWidget(root, "HarnessSummary");
        _harnessOnly.Clear();
        for (int i = 1; Proto.FindWidget(root, "HarnessOnly" + i) is var w && w != Entity.Null; i++) _harnessOnly.Add(w);
        RefreshHarnessLists(null);
    }

    private void DetachHarness()
    {
        ClearHarnessEntities();
        _harnessLabel = _harnessPaletteLabel = _harnessPartLabel = _harnessSymButton = _harnessPlaceButton = _harnessIdInput = _harnessSummary = Entity.Null;
        _harnessOnly.Clear();
        _harnessMode = false;
        _harnessHasHover = false;
    }

    private void RefreshHarnessLists(string? includeHarness)
    {
        _harnessIds.Clear();
        _harnessIds.AddRange(Proto.EnumeratePrototypes<ArmorHarnessPrototype>().Select(h => h.ID));
        if (includeHarness != null && !_harnessIds.Contains(includeHarness)) _harnessIds.Add(includeHarness);
        _harnessIds.Sort(StringComparer.OrdinalIgnoreCase);

        _harnessPalette.Clear();
        foreach (var s in ArmorHarnessAuthoring.ShapeTemplates) _harnessPalette.Add("Shape: " + s);
        foreach (var id in _pieceIds) _harnessPalette.Add("Piece: " + id);
        _harnessPaletteIndex = Math.Clamp(_harnessPaletteIndex, 0, Math.Max(0, _harnessPalette.Count - 1));
    }

    /// <summary>Switches into or out of KSP-style Harness Builder mode.</summary>
    public void SetHarnessMode(bool on)
    {
        if (on)
        {
            _pieceMode = false;
            _harnessMode = true;
            _layer = 0;
            _testPoint = null;
            _resultText = string.Empty;
            string initial = _protoIds.Contains(_view.PreviewPrototype) ? _view.PreviewPrototype
                : _protoIds.Contains(DefaultPrototype) ? DefaultPrototype : _protoIds.FirstOrDefault() ?? string.Empty;
            if (!SkeletonHierarchy.IsAlive(_view.Preview) && initial.Length > 0)
                LoadPrototype(initial);
            _view.FocusOffset = new Vector3(0f, 1.05f, 0f);
            _view.Distance = 2.8f;
            RefreshHarnessLists(_workingHarness.ID);
            if (_harnessEntities.Count == 0 && _workingHarness.Parts.Count > 0 && SkeletonHierarchy.IsAlive(_view.Preview))
                RebuildHarnessEntities();
            SetStatus("KSP Harness Builder: pick a part, hover over any bone or plate to stick/stack it (X = Symmetry, P = Place/Gizmo).");
        }
        else
        {
            ClearHarnessEntities();
            _harnessMode = false;
            _harnessHasHover = false;
        }
        _uiDirty = true;
    }

    public void LoadHarness(string id)
    {
        var saved = Proto.TryIndex<ArmorHarnessPrototype>(id);
        _workingHarness = saved != null
            ? ArmorHarnessAuthoring.Clone(saved)
            : new ArmorHarnessPrototype { ID = id, Name = id, Skeleton = _view.PreviewPrototype.Length > 0 ? _view.PreviewPrototype : DefaultPrototype };
        _nextSymmetryGroup = _workingHarness.Parts.Count > 0 ? _workingHarness.Parts.Max(p => p.SymmetryGroup) + 1 : 1;
        _harnessPartIndex = _workingHarness.Parts.Count > 0 ? 0 : -1;
        _harnessDirty = false;
        Edits.Reset();
        SetText(_harnessIdInput, id);
        if (SkeletonHierarchy.IsAlive(_view.Preview)) RebuildHarnessEntities();
        SetStatus(saved != null ? $"Loaded harness '{id}' ({_workingHarness.Parts.Count} parts)." : $"Started new harness '{id}'.");
    }

    private void ClearHarnessEntities()
    {
        foreach (var e in _harnessEntities)
        {
            if (SkeletonHierarchy.IsAlive(e))
            {
                _pieces.Unequip(e);
                DespawnEntity(e);
            }
        }
        _harnessEntities.Clear();
    }

    private void RebuildHarnessEntities()
    {
        ClearHarnessEntities();
        if (!SkeletonHierarchy.IsAlive(_view.Preview)) return;
        foreach (var part in _workingHarness.Parts)
        {
            var e = _pieces.EquipHarnessPart(_view.Preview, part);
            _harnessEntities.Add(e);
        }
        _harnessPartIndex = Math.Clamp(_harnessPartIndex, -1, _workingHarness.Parts.Count - 1);
    }

    private bool HandleHarness(string action, string text)
    {
        switch (action)
        {
            case "arm:h-sym":
                _harnessSymmetry = !_harnessSymmetry;
                SetStatus(_harnessSymmetry ? "Symmetry ON (Mirror X across character)." : "Symmetry OFF (single part placement).");
                return true;

            case "arm:h-place":
                _harnessPlaceMode = !_harnessPlaceMode;
                SetStatus(_harnessPlaceMode ? "Tool: Click body or plate to STICK/STACK new part." : "Tool: Click placed part to TWEAK with 3D gizmo.");
                return true;

            case "arm:h-remove":
                RemoveSelectedHarnessPart();
                return true;

            case "arm:h-clear":
                _workingHarness.Parts.Clear();
                ClearHarnessEntities();
                _harnessPartIndex = -1;
                _harnessDirty = true;
                SetStatus("Cleared all harness parts.");
                return true;

            case "arm:h-save":
                SaveHarness((text.Length > 0 ? text : GetText(_harnessIdInput)).Trim());
                return true;
        }
        return false;
    }

    public void SaveHarness(string id)
    {
        if (!PrototypeFileWriter.IsValidId(id)) { SetStatus("Harness ids may use letters, digits, '_', '-' and '.'."); return; }
        _workingHarness.ID = id;
        _workingHarness.Name = id;
        if (_view.PreviewPrototype.Length > 0) _workingHarness.Skeleton = _view.PreviewPrototype;
        try
        {
            string path = ArmorHarnessAuthoring.Save(_workingHarness);
            Proto.RegisterDataPrototype(ArmorHarnessAuthoring.Clone(_workingHarness));
            RefreshHarnessLists(id);
            _harnessDirty = false;
            Edits.SavedPart(3);
            SetText(_harnessIdInput, id);
            SetStatus($"Saved harness '{id}' ({_workingHarness.Parts.Count} parts) to {path}");
        }
        catch (Exception ex)
        {
            LogError($"Saving armor harness '{id}' failed: {ex.Message}");
            SetStatus($"Save failed: {ex.Message}");
        }
    }

    private void RemoveSelectedHarnessPart()
    {
        if (_harnessPartIndex < 0 || _harnessPartIndex >= _workingHarness.Parts.Count) return;
        var part = _workingHarness.Parts[_harnessPartIndex];
        int symGroup = _harnessSymmetry ? part.SymmetryGroup : 0;

        // Remove the selected part (and its symmetry partner if symmetry is active)
        for (int i = _workingHarness.Parts.Count - 1; i >= 0; i--)
        {
            if (i == _harnessPartIndex || (symGroup > 0 && _workingHarness.Parts[i].SymmetryGroup == symGroup))
                _workingHarness.Parts.RemoveAt(i);
        }
        RebuildHarnessEntities();
        _harnessPartIndex = Math.Min(_harnessPartIndex, _workingHarness.Parts.Count - 1);
        _harnessDirty = true;
        SetStatus(symGroup > 0 ? $"Removed '{part.Name}' and its mirror." : $"Removed '{part.Name}'.");
    }

    private void UpdateHarnessInputAndGizmo()
    {
        _harnessHasHover = false;
        _harnessHoverPart = -1;
        if (!_rigReady || !SkeletonHierarchy.IsAlive(_view.Preview)) return;

        // Quick hotkeys: X = Symmetry toggle, P = Place/Gizmo toggle, Delete = remove selected part
        if (_interaction.FocusedWidget == Entity.Null)
        {
            if (Input.IsKeyPressed(Key.X)) { _harnessSymmetry = !_harnessSymmetry; _uiDirty = true; }
            if (Input.IsKeyPressed(Key.P)) { _harnessPlaceMode = !_harnessPlaceMode; _uiDirty = true; }
            if (Input.IsKeyPressed(Key.Delete) && _harnessPartIndex >= 0) RemoveSelectedHarnessPart();
        }

        bool allow = !Input.IsMouseCapturedByUi;
        var eye = CameraPosition;

        // In Select/Gizmo mode, drive the 3D TransformGizmo on the selected harness part
        if (!_harnessPlaceMode && _harnessPartIndex >= 0 && _harnessPartIndex < _harnessEntities.Count && SkeletonHierarchy.IsAlive(_harnessEntities[_harnessPartIndex]))
        {
            var e = _harnessEntities[_harnessPartIndex];
            var part = _workingHarness.Parts[_harnessPartIndex];
            if (_pieces.TryWornPose(in e.Get<ArmorPieceComponent>(), out var pos, out var rot))
            {
                var scale = part.Scale;
                if (Gizmo.Update(ref pos, ref rot, ref scale, eye, allow))
                {
                    ApplyHarnessWorldTransform(_harnessPartIndex, pos, rot, scale);
                }
                if (Gizmo.Dragging || Gizmo.Hover != TransformGizmo.Handle.None) return;
            }
        }

        if (!allow || !EditorViewport.TryMouseRay(out var ro, out var rd)) return;

        // Raycast both already-placed harness pieces (for stacking & picking!) and bone colliders.
        float bestDist = float.MaxValue;
        string bestBone = string.Empty;
        Vector3D<double> bestPt = default;
        Vector3 bestNormal = Vector3.UnitZ;
        int bestPart = -1;

        for (int i = 0; i < _harnessEntities.Count; i++)
        {
            var e = _harnessEntities[i];
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            _panelHits.Clear();
            _pieces.AddPanels(e, ro, rd, 1000f, _panelHits);
            foreach (var h in _panelHits)
            {
                if (h.Distance < bestDist)
                {
                    bestDist = h.Distance;
                    bestPt = ro + (rd * h.Distance).ToDouble();
                    bestNormal = h.Normal;
                    bestBone = _workingHarness.Parts[i].Bone;
                    bestPart = i;
                }
            }
        }

        if (_colliders != null)
        {
            for (int i = 0; i < _colliders.Bodies.Count; i++)
            {
                var pose = PoseOf(_colliders.Bodies[i], out bool ok);
                if (!ok) continue;
                if (BoneColliderMath.Raycast(_colliders.Bodies[i], pose, ro, rd, 1000f, out var hit) && hit.Distance < bestDist)
                {
                    bestDist = hit.Distance;
                    bestPt = hit.Point;
                    bestNormal = hit.Normal;
                    bestBone = _colliders.Bodies[i].Bone;
                    bestPart = -1;
                }
            }
        }

        if (bestDist < float.MaxValue && bestBone.Length > 0)
        {
            _harnessHasHover = true;
            _harnessHoverBone = bestBone;
            _harnessHoverPoint = bestPt;
            _harnessHoverNormal = bestNormal;
            _harnessHoverPart = bestPart;

            if (Input.IsMouseButtonPressed(MouseButton.Left))
            {
                _testPoint = bestPt;
                _testNormal = bestNormal;
                if (_harnessPlaceMode)
                {
                    StickHarnessPartAt(bestBone, bestPt, bestNormal);
                }
                else if (bestPart >= 0)
                {
                    _harnessPartIndex = bestPart;
                    _uiDirty = true;
                    SetStatus($"Selected '{_workingHarness.Parts[bestPart].Name}' on '{bestBone}'.");
                }
            }
        }
    }

    /// <summary>Sticks the currently chosen palette part onto <paramref name="bone"/> at the surface point/normal, with optional KSP X-symmetry.</summary>
    public void StickHarnessPartAt(string bone, Vector3D<double> worldPoint, Vector3 worldNormal)
    {
        if (!TryBoneBasis(bone, out var bonePos, out var boneRot)) return;

        var worldRot = FromTo(Vector3.UnitZ, worldNormal);
        var invBone = Quaternion.Inverse(boneRot);
        Vector3 localOffset = Vector3.Transform((worldPoint - bonePos).ToFloat() + worldNormal * 0.008f, invBone);
        Quaternion localRot = Quaternion.Normalize(Quaternion.Concatenate(worldRot, invBone));

        var primary = BuildSelectedPalettePart(bone, localOffset, localRot);
        int symGroup = 0;

        // Check if we should create a mirrored twin across the character's sagittal plane (X = 0)
        ArmorHarnessPart? mirror = null;
        if (_harnessSymmetry && SkeletonHierarchy.IsAlive(_view.Preview))
        {
            ref readonly var rigT = ref _view.Preview.Get<TransformComponent>();
            Vector3 rigOrigin = rigT.Position.ToFloat();
            Quaternion rigRot = rigT.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(rigT.Rotation) : Quaternion.Identity;
            Vector3 relLocal = Vector3.Transform(worldPoint.ToFloat() - rigOrigin, Quaternion.Inverse(rigRot));

            string mirrorBone = ArmorHarnessAuthoring.MirrorBoneName(bone);
            bool distinctBone = !string.Equals(mirrorBone, bone, StringComparison.Ordinal);
            bool offCenter = MathF.Abs(relLocal.X) > 0.025f;

            if ((distinctBone || offCenter) && TryBoneBasis(mirrorBone, out var mBonePos, out var mBoneRot))
            {
                symGroup = _nextSymmetryGroup++;
                primary.SymmetryGroup = symGroup;
                ArmorHarnessAuthoring.MirrorPoseAcrossRigX(rigOrigin, rigRot, worldPoint.ToFloat() + worldNormal * 0.008f, worldRot, out var mWorldPos, out var mWorldRot);
                var invMBone = Quaternion.Inverse(mBoneRot);
                Vector3 mLocalOffset = Vector3.Transform(mWorldPos - mBonePos.ToFloat(), invMBone);
                Quaternion mLocalRot = Quaternion.Normalize(Quaternion.Concatenate(mWorldRot, invMBone));
                mirror = ArmorHarnessAuthoring.ClonePart(primary);
                mirror.Bone = mirrorBone;
                mirror.Offset = mLocalOffset;
                mirror.Rotation = mLocalRot;
                mirror.SymmetryGroup = symGroup;
                mirror.Name = primary.Name + " (R)";
                primary.Name += " (L)";
            }
        }

        _workingHarness.Parts.Add(primary);
        if (mirror != null) _workingHarness.Parts.Add(mirror);

        RebuildHarnessEntities();
        _harnessPartIndex = mirror != null ? _workingHarness.Parts.Count - 2 : _workingHarness.Parts.Count - 1;
        _harnessDirty = true;
        _uiDirty = true;
        SetStatus(mirror != null
            ? $"Stuck '{primary.Shape}' symmetrically on '{bone}' & '{mirror.Bone}'."
            : $"Stuck '{primary.Shape}' on '{bone}'.");
    }

    private ArmorHarnessPart BuildSelectedPalettePart(string bone, Vector3 offset, Quaternion rot)
    {
        string entry = _harnessPalette.Count > 0 ? _harnessPalette[Math.Clamp(_harnessPaletteIndex, 0, _harnessPalette.Count - 1)] : "Shape: FlatPlate";
        if (entry.StartsWith("Piece: ", StringComparison.Ordinal))
        {
            string pieceId = entry["Piece: ".Length..];
            return new ArmorHarnessPart
            {
                Name = $"{pieceId} ({bone})",
                PieceId = pieceId,
                Shape = pieceId,
                Bone = bone,
                Offset = offset,
                Rotation = rot,
                Scale = Vector3.One
            };
        }

        string shape = entry.StartsWith("Shape: ", StringComparison.Ordinal) ? entry["Shape: ".Length..] : "FlatPlate";
        var part = ArmorHarnessAuthoring.CreateShapeTemplate(shape, bone, offset, rot, FirstMaterial());
        part.Name = $"{shape} ({bone})";
        return part;
    }

    private void ApplyHarnessWorldTransform(int index, Vector3D<double> worldPos, Quaternion worldRot, Vector3 scale)
    {
        var part = _workingHarness.Parts[index];
        if (!TryBoneBasis(part.Bone, out var bonePos, out var boneRot)) return;
        var invBone = Quaternion.Inverse(boneRot);
        part.Offset = Vector3.Transform((worldPos - bonePos).ToFloat(), invBone);
        part.Rotation = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Normalize(worldRot), invBone));
        part.Scale = new Vector3(MathF.Max(0.15f, scale.X), MathF.Max(0.15f, scale.Y), MathF.Max(0.15f, scale.Z));
        SyncHarnessEntity(index);

        // Live KSP symmetry update for paired mirror part
        if (_harnessSymmetry && part.SymmetryGroup > 0 && SkeletonHierarchy.IsAlive(_view.Preview))
        {
            ref readonly var rigT = ref _view.Preview.Get<TransformComponent>();
            Vector3 rigOrigin = rigT.Position.ToFloat();
            Quaternion rigRot = rigT.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(rigT.Rotation) : Quaternion.Identity;
            ArmorHarnessAuthoring.MirrorPoseAcrossRigX(rigOrigin, rigRot, worldPos.ToFloat(), worldRot, out var mWorldPos, out var mWorldRot);
            for (int i = 0; i < _workingHarness.Parts.Count; i++)
            {
                if (i == index || _workingHarness.Parts[i].SymmetryGroup != part.SymmetryGroup) continue;
                var twin = _workingHarness.Parts[i];
                if (!TryBoneBasis(twin.Bone, out var mBonePos, out var mBoneRot)) continue;
                var invMBone = Quaternion.Inverse(mBoneRot);
                twin.Offset = Vector3.Transform(mWorldPos - mBonePos.ToFloat(), invMBone);
                twin.Rotation = Quaternion.Normalize(Quaternion.Concatenate(mWorldRot, invMBone));
                twin.Scale = part.Scale;
                SyncHarnessEntity(i);
            }
        }
        _harnessDirty = true;
        _uiDirty = true;
    }

    private void SyncHarnessEntity(int index)
    {
        if (index < 0 || index >= _harnessEntities.Count || !SkeletonHierarchy.IsAlive(_harnessEntities[index])) return;
        var e = _harnessEntities[index];
        var part = _workingHarness.Parts[index];
        if (!e.Has<ArmorPieceComponent>()) return;
        ref var ap = ref e.Get<ArmorPieceComponent>();
        ap.WornBone = part.Bone;
        ap.WornOffset = part.Offset;
        ap.WornRotation = part.SafeRotation;
        ap.WornScale = part.Scale;
    }

    private bool TryBoneBasis(string bone, out Vector3D<double> position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        if (!_boneLookup.TryGetValue(bone, out var b) || !SkeletonHierarchy.IsAlive(b)) return false;
        var m = b.Get<TransformComponent>().WorldMatrix;
        if (m.M44 == 0.0) m = SkeletonHierarchy.ComputeWorldMatrix(b);
        position = m.GetTranslation();
        rotation = BoneColliderMath.ExtractRotation(m);
        return true;
    }

    private void DrawHarnessOverlay()
    {
        var pen = _view.Pen;
        var eye = CameraPosition;

        // Draw subtle ghost preview when hovering over a bone or placed plate in Place mode
        if (_harnessPlaceMode && _harnessHasHover)
        {
            var rot = FromTo(Vector3.UnitZ, _harnessHoverNormal);
            DrawGhostBox(pen, _harnessHoverPoint + (_harnessHoverNormal * 0.01f).ToDouble(), rot, new Vector3(0.14f, 0.16f, 0.02f), HarnessGhostColor);

            if (_harnessSymmetry && SkeletonHierarchy.IsAlive(_view.Preview))
            {
                ref readonly var rigT = ref _view.Preview.Get<TransformComponent>();
                Vector3 rigOrigin = rigT.Position.ToFloat();
                Quaternion rigRot = rigT.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(rigT.Rotation) : Quaternion.Identity;
                ArmorHarnessAuthoring.MirrorPoseAcrossRigX(rigOrigin, rigRot, _harnessHoverPoint.ToFloat() + _harnessHoverNormal * 0.01f, rot, out var mPos, out var mRot);
                DrawGhostBox(pen, mPos.ToDouble(), mRot, new Vector3(0.14f, 0.16f, 0.02f), HarnessMirrorGhostColor);
            }
        }

        // Draw selection highlight & 3D gizmo on the selected harness part
        if (!_harnessPlaceMode && _harnessPartIndex >= 0 && _harnessPartIndex < _harnessEntities.Count && SkeletonHierarchy.IsAlive(_harnessEntities[_harnessPartIndex]))
        {
            var e = _harnessEntities[_harnessPartIndex];
            if (e.Has<ArmorPieceComponent>() && _pieces.TryWornPose(in e.Get<ArmorPieceComponent>(), out var pos, out var rot))
            {
                DrawGhostBox(pen, pos, rot, new Vector3(0.16f, 0.16f, 0.03f), HarnessSelectedColor);
                Gizmo.Draw(pen, pos, Gizmo.Local ? rot : Quaternion.Identity, eye);
            }
        }
    }

    private static void DrawGhostBox(Asswipe.Client.Graphics.Overlay.OverlayPen pen, Vector3D<double> center, Quaternion rot, Vector3 size, Vector4 color)
    {
        Vector3 h = size * 0.5f;
        Vector3D<double> C(int k) => center + Vector3.Transform(new Vector3((k & 1) != 0 ? h.X : -h.X, (k & 2) != 0 ? h.Y : -h.Y, (k & 4) != 0 ? h.Z : -h.Z), rot).ToDouble();
        for (int k = 0; k < 8; k++)
            for (int bit = 1; bit <= 4; bit <<= 1)
                if ((k & bit) == 0) pen.Line(C(k), C(k | bit), color, 2.2f);
        pen.Arrow(center, center + (Vector3.Transform(Vector3.UnitZ, rot) * 0.07f).ToDouble(), color, 2f, 0.018f);
    }

    private void RefreshHarnessUi()
    {
        foreach (var w in _harnessOnly)
            if (w.IsAlive() && w.Has<WidgetComponent>()) w.Get<WidgetComponent>().Visible = _harnessMode;
        if (!_harnessMode) return;

        SetText(_harnessLabel, _workingHarness.ID + (_harnessDirty ? " *" : ""));
        SetText(_harnessPaletteLabel, _harnessPalette.Count > 0 ? _harnessPalette[_harnessPaletteIndex] : "(no parts)");
        SetText(_harnessPartLabel, _harnessPartIndex >= 0 && _harnessPartIndex < _workingHarness.Parts.Count
            ? $"{_harnessPartIndex + 1}/{_workingHarness.Parts.Count} {_workingHarness.Parts[_harnessPartIndex].Name}"
            : $"- / {_workingHarness.Parts.Count}");
        SetText(_harnessSymButton, _harnessSymmetry ? "Symmetry: Mirror X" : "Symmetry: Off");
        SetText(_harnessPlaceButton, _harnessPlaceMode ? "Tool: Stick Part (P)" : "Tool: Gizmo Tweak (P)");

        float totalMass = _workingHarness.Parts.Sum(p => p.Panels.Sum(pn => ArmorPieceAuthoring.PanelMassKg(pn, _damage.Material)));
        SetText(_harnessSummary, $"Harness: {_workingHarness.Parts.Count} parts, ~{totalMass:0.0} kg\nHover bone/plate + LMB to stick");
    }
}
