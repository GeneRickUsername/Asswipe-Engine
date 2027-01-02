using Asswipe.Shared.Editor;
using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Maps;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Dedicated 3D Armor Workshop ("ArmorWorkshop"):
/// Spawns a <c>PlayerEntity</c> mannequin with live pose previews (<c>Idle/Aim/Crouch/Sprint</c>),
/// sticks 3D <see cref="ArmorPieceComponent"/> plates onto mannequin bones via <see cref="ArmorPieceSystem"/>,
/// supports Translate/Rotate/Non-Uniform XYZ Scale + 2x Mirror Symmetry (<c>X</c>), material &amp; thickness tuning,
/// granular <see cref="ArmorZoneFlags"/> conflict checks, and saves into a unified <see cref="ArmorHarnessPrototype"/>.
/// </summary>
public sealed class ArmorWorkshopSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private SinglePlayerSystem _singlePlayer = default!;
    [Dependency] private MapBrushSystem _brushes = default!;
    [Dependency] private ArmorPieceSystem _armorPiecesSys = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    public const string ScreenId = "ArmorWorkshop";

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -57;

    private sealed class StuckArmorPiece
    {
        public string Name = string.Empty;
        public string Shape = "FlatPlate";
        public string Bone = "chest";
        public ArmorZoneFlags Zones;
        public Vector3 BoneOffset;
        public Quaternion Rotation = Quaternion.Identity;
        public Vector3 Scale = Vector3.One;
        public Vector3 BaseHalfExtents = new(0.14f, 0.16f, 0.04f);
        public float ThicknessMm = 12f;
        public string MaterialId = "MildSteel";
        public Vector4 Color = new(0.32f, 0.36f, 0.42f, 1f);
        public Entity LivePiece = Entity.Null;
        public int MirrorPartner = -1;

        public StuckArmorPiece WithoutLive()
        {
            var copy = (StuckArmorPiece)MemberwiseClone();
            copy.LivePiece = Entity.Null;
            return copy;
        }
    }

    private static readonly (string Name, string Shape, string Bone, ArmorZoneFlags Zones, Vector3 BoneOffset, Vector3 HalfExtents, float Mm, Vector4 Color)[] ArmorPalette =
    [
        ("Skull Cap",       "SkullCap",   "head",        ArmorZoneFlags.SkullCap,   new(0f, 0.08f, -0.02f), new(0.11f, 0.08f, 0.12f),  8f, new(0.28f, 0.34f, 0.26f, 1f)),
        ("Gas Mask",        "GasMask",    "head",        ArmorZoneFlags.GasMask,    new(0f, -0.02f, 0.10f), new(0.08f, 0.07f, 0.07f),  6f, new(0.16f, 0.18f, 0.20f, 1f)),
        ("Full Helmet",     "FullHelmet", "head",        ArmorZoneFlags.FullHelmet, new(0f, 0.04f,  0.01f), new(0.13f, 0.14f, 0.14f), 14f, new(0.26f, 0.30f, 0.38f, 1f)),
        ("Chest Plate",     "ChestPlate", "chest",       ArmorZoneFlags.TorsoFront, new(0f, 0.04f,  0.14f), new(0.18f, 0.20f, 0.04f), 18f, new(0.32f, 0.36f, 0.42f, 1f)),
        ("Back Plate",      "BackPlate",  "chest",       ArmorZoneFlags.TorsoBack,  new(0f, 0.04f, -0.14f), new(0.18f, 0.20f, 0.04f), 16f, new(0.30f, 0.33f, 0.38f, 1f)),
        ("Pauldron",        "Pauldron",   "upper_arm.L", ArmorZoneFlags.ShoulderL,  new(0.05f, 0.06f, 0f),  new(0.10f, 0.10f, 0.11f), 12f, new(0.36f, 0.40f, 0.46f, 1f)),
        ("Forearm Bracer",  "LimbGuard",  "forearm.L",   ArmorZoneFlags.ArmL,       new(0.02f, 0.0f,  0f),  new(0.06f, 0.13f, 0.06f), 10f, new(0.34f, 0.37f, 0.42f, 1f)),
        ("Shin Greave",     "LimbGuard",  "shin.L",      ArmorZoneFlags.LegL,       new(0f, 0.0f,   0.06f), new(0.07f, 0.18f, 0.06f), 12f, new(0.34f, 0.37f, 0.42f, 1f)),
        ("Shield Node",     "ShieldNode", "chest",       ArmorZoneFlags.None,       new(0f, 0.10f, -0.18f), new(0.07f, 0.07f, 0.05f),  5f, new(0.48f, 0.24f, 0.72f, 1f))
    ];

    private static readonly string[] PoseNames = ["Idle", "Aim", "Crouch", "Sprint"];
    private static readonly string[] MaterialIds = ["MildSteel", "HardenedSteel", "Ceramic", "Aramid", "Leather", "Mail"];

    private static readonly Vector4 HullColor = new(0.35f, 0.85f, 1.0f, 0.85f);
    private static readonly Vector4 SelectedColor = new(1.0f, 0.82f, 0.22f, 1.0f);

    private EditorViewport _view = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null, _pedestalEntity = Entity.Null;
    private Entity _nameInput, _scaleInput, _thickInput, _stickBtn, _poseBtn, _mirrorBtn, _materialBtn, _summaryLabel, _selectedLabel, _statusLabel, _equippedTitle;
    private readonly Entity[] _paletteSlots = new Entity[10];
    private readonly Entity[] _equippedSlots = new Entity[10];
    private readonly Queue<string> _pending = new();

    private readonly List<StuckArmorPiece> _armorPieces = new();
    private int _paletteIdx;
    private int _selectedArmor = -1;
    private int _poseIdx;
    private bool _mirrorSymmetry = true;
    private string _harnessName = "CustomArmorHarness";
    private string _statusText = "Armor Workshop ready.";
    private bool _uiDirty = true;
    private string _savedPieces = string.Empty;

    public TransformGizmo Gizmo { get; } = new() { ShowScale = true, Local = true, MoveSnap = 0.005f, RotateSnapDegrees = 5f };

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, new Vector3D<double>(0, 5650, 0), "EditorOverlayDot") { MaxDistance = 12f };
    }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (_screens.CurrentScreen != ScreenId) return;
        if (!ev.Widget.IsAlive() || !ev.Widget.Has<WidgetClickActionComponent>()) return;
        string? action = ev.Widget.Get<WidgetClickActionComponent>().Action;
        if (string.IsNullOrEmpty(action) || !action.StartsWith("aw:", StringComparison.Ordinal)) return;
        _pending.Enqueue(action);
    }

    private readonly UnsavedGuard _leaveGuard = new();

    private EditorUndo? _edits;
    /// <summary>What Ctrl+Z takes back.</summary>
    public EditorUndo Edits => _edits ??= new EditorUndo(() => [_armorPieces.Select(p => p.WithoutLive()).ToList()], PutBack, SetStatus);

    private void PutBack(object?[] was)
    {
        int at = _selectedArmor;
        DespawnArmorPieces();
        foreach (var p in (List<StuckArmorPiece>)was[0]!)
        {
            int made = SpawnArmorPieceOnMannequin(p.Name, p.Shape, p.Bone, p.Zones, p.BoneOffset, p.BaseHalfExtents, p.ThicknessMm, p.Color);
            p.LivePiece = _armorPieces[made].LivePiece;
            _armorPieces[made] = p;
            SyncStuckPieceToComponent(p);
        }
        _selectedArmor = Math.Min(at, _armorPieces.Count - 1);
        _uiDirty = true;
    }

    [Event]
    public void OnLeaving(ref UiScreenLeavingEvent ev)
    {
        if (ev.Cancelled || ev.From != ScreenId || !_leaveGuard.Holds(Pieces() != _savedPieces)) return;
        ev.Cancelled = true;
        SetStatus(UnsavedGuard.Message);
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (_screens.CurrentScreen != ScreenId) return;
        string val = (ev.Text ?? string.Empty).Trim();
        switch (ev.Action)
        {
            case "aw:set-name":
                if (val.Length > 0)
                {
                    _harnessName = SanitizeId(val);
                    SetText(_nameInput, _harnessName);
                    SetStatus($"Harness name set to '{_harnessName}'.");
                }
                break;
            case "aw:set-scale":
                if (TryParseScale(val, out Vector3 newScale) && _selectedArmor >= 0 && _selectedArmor < _armorPieces.Count)
                {
                    ApplyScaleToSelected(Vector3.Clamp(newScale, new Vector3(0.15f), new Vector3(5.0f)));
                }
                break;
            case "aw:set-mm":
                if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float mm) && _selectedArmor >= 0 && _selectedArmor < _armorPieces.Count)
                {
                    ApplyThicknessToSelected(Math.Clamp(mm, 1f, 150f));
                }
                break;
        }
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
        HandleInput();
        Edits.Update(busy: Gizmo.Dragging);
        ApplyMannequinPose();
        DrawOverlay();
        if (_uiDirty) RefreshUi();
    }

    private void Attach(Entity root)
    {
        _root = _view.Screen = root;
        _overlay = Proto.FindWidget(root, "Overlay");
        _nameInput = Proto.FindWidget(root, "ArmorNameInput");
        _scaleInput = Proto.FindWidget(root, "ArmorScaleInput");
        _thickInput = Proto.FindWidget(root, "ArmorThickInput");
        _stickBtn = Proto.FindWidget(root, "StickButton");
        _poseBtn = Proto.FindWidget(root, "PoseButton");
        _mirrorBtn = Proto.FindWidget(root, "MirrorButton");
        _materialBtn = Proto.FindWidget(root, "MaterialButton");
        _summaryLabel = Proto.FindWidget(root, "SummaryLabel");
        _selectedLabel = Proto.FindWidget(root, "SelectedLabel");
        _statusLabel = Proto.FindWidget(root, "StatusLabel");
        _equippedTitle = Proto.FindWidget(root, "EquippedTitle");

        for (int i = 0; i < _paletteSlots.Length; i++)
            _paletteSlots[i] = Proto.FindWidget(root, $"PalSlot{i}");
        for (int i = 0; i < _equippedSlots.Length; i++)
            _equippedSlots[i] = Proto.FindWidget(root, $"EqSlot{i}");

        _singlePlayer.Leave();
        _view.EnsureCamera();
        SpawnPedestal();

        _view.LoadPreview("PlayerEntity", out _);
        _view.Distance = 2.6f;
        _view.Pitch = 0.12f;
        _view.Yaw = 0.35f;
        _view.FocusOffset = new Vector3(0f, 1.15f, 0f);
        SetText(_nameInput, _harnessName);
        SetStatus("Click any armor piece on the right to stick it on, drag the 3D gizmo, mirror (X), test poses, save.");
        _uiDirty = true;
    }

    private void SpawnPedestal()
    {
        if (_pedestalEntity.IsAlive()) DespawnEntity(_pedestalEntity);
        uint mesh = _brushes.CubeMesh(new Vector4(0.16f, 0.19f, 0.23f, 1.0f));
        if (mesh == 0) return;
        _pedestalEntity = SpawnEntity();
        AddComponent(_pedestalEntity, new TransformComponent
        {
            Position = _view.Origin + new Vector3D<double>(0.0, -0.05, 0.0),
            Rotation = Quaternion.Identity,
            Scale = new Vector3(1.8f, 0.08f, 1.8f)
        });
        AddComponent(_pedestalEntity, new RenderMeshComponent { MeshId = mesh });
    }

    private void Detach()
    {
        DespawnArmorPieces();
        _savedPieces = string.Empty;
        Edits.Reset();
        if (_pedestalEntity.IsAlive()) DespawnEntity(_pedestalEntity);
        _pedestalEntity = Entity.Null;

        var stray = new List<Entity>();
        var stageQ = new QueryDescription().WithAll<TransformComponent>().WithNone<WidgetRectComponent>();
        Core.World.Query(in stageQ, (Entity e, ref TransformComponent t) =>
        {
            if (e == _view.Camera || e == _view.Sun) return;
            if ((t.Position - _view.Origin).LengthSquared < 15.0 * 15.0) stray.Add(e);
        });
        for (int i = 0; i < stray.Count; i++)
            if (stray[i].IsAlive()) DespawnEntity(stray[i]);

        _view.Close();
        _root = _overlay = _nameInput = _scaleInput = _thickInput = _stickBtn = _poseBtn = _mirrorBtn = _materialBtn = _summaryLabel = _selectedLabel = _statusLabel = _equippedTitle = Entity.Null;
        Array.Clear(_paletteSlots);
        Array.Clear(_equippedSlots);
    }

    private void DespawnArmorPieces()
    {
        if (_view.Preview.IsAlive()) _armorPiecesSys.StripAll(_view.Preview);
        foreach (var p in _armorPieces)
            if (p.LivePiece.IsAlive()) DespawnEntity(p.LivePiece);
        _armorPieces.Clear();
        _selectedArmor = -1;
    }

    private void HandleAction(string action)
    {
        if (action.StartsWith("aw:pal:", StringComparison.Ordinal) && int.TryParse(action.AsSpan("aw:pal:".Length), out int palIdx))
        {
            if (palIdx >= 0 && palIdx < ArmorPalette.Length)
            {
                _paletteIdx = palIdx;
                StickArmorPiece();
            }
            return;
        }
        if (action.StartsWith("aw:eq:", StringComparison.Ordinal) && int.TryParse(action.AsSpan("aw:eq:".Length), out int eqIdx))
        {
            if (eqIdx >= 0 && eqIdx < _armorPieces.Count)
            {
                _selectedArmor = eqIdx;
                SetStatus($"Selected {_armorPieces[eqIdx].Name} on {_armorPieces[eqIdx].Bone} ({_armorPieces[eqIdx].MaterialId} {_armorPieces[eqIdx].ThicknessMm:0}mm).");
            }
            return;
        }

        switch (action)
        {
            case "aw:stick":
                StickArmorPiece();
                break;
            case "aw:remove":
                RemoveSelectedArmorPiece();
                break;
            case "aw:clear":
                DespawnArmorPieces();
                SetStatus("Cleared all armor pieces from mannequin.");
                break;
            case "aw:pose":
                _poseIdx = (_poseIdx + 1) % PoseNames.Length;
                SetStatus($"Mannequin Pose Preview: {PoseNames[_poseIdx]}");
                break;
            case "aw:mirror":
                _mirrorSymmetry = !_mirrorSymmetry;
                SetStatus(_mirrorSymmetry ? "Mirror Symmetry: 2x (X)" : "Mirror Symmetry: 1x");
                break;
            case "aw:material":
                if (_selectedArmor >= 0 && _selectedArmor < _armorPieces.Count)
                {
                    var p = _armorPieces[_selectedArmor];
                    int next = (Array.IndexOf(MaterialIds, p.MaterialId) + 1) % MaterialIds.Length;
                    p.MaterialId = MaterialIds[next];
                    if (p.MirrorPartner >= 0 && p.MirrorPartner < _armorPieces.Count)
                        _armorPieces[p.MirrorPartner].MaterialId = p.MaterialId;
                    SetStatus($"{p.Name} material -> {p.MaterialId}");
                }
                else SetStatus("Select an equipped piece first to change its material.");
                break;
            case "aw:mm-down":
                if (_selectedArmor >= 0 && _selectedArmor < _armorPieces.Count)
                    ApplyThicknessToSelected(Math.Clamp(_armorPieces[_selectedArmor].ThicknessMm - 2f, 1f, 150f));
                break;
            case "aw:mm-up":
                if (_selectedArmor >= 0 && _selectedArmor < _armorPieces.Count)
                    ApplyThicknessToSelected(Math.Clamp(_armorPieces[_selectedArmor].ThicknessMm + 2f, 1f, 150f));
                break;
            case "aw:scale-reset":
                if (_selectedArmor >= 0 && _selectedArmor < _armorPieces.Count)
                    ApplyScaleToSelected(Vector3.One);
                break;
            case "aw:save":
                SaveArmorHarness();
                break;
            case "aw:advanced":
                _screens.Leave(ArmorEditorSystem.ScreenId);
                break;
            case "aw:close":
                _screens.Leave("EditorSelector");
                break;
        }
    }

    private void ApplyScaleToSelected(Vector3 scale)
    {
        var p = _armorPieces[_selectedArmor];
        p.Scale = scale;
        SyncStuckPieceToComponent(p);
        if (p.MirrorPartner >= 0 && p.MirrorPartner < _armorPieces.Count)
        {
            var m = _armorPieces[p.MirrorPartner];
            m.Scale = scale;
            SyncStuckPieceToComponent(m);
        }
        SetStatus($"Scaled {p.Name} -> {scale.X:0.##}, {scale.Y:0.##}, {scale.Z:0.##}");
    }

    private void ApplyThicknessToSelected(float mm)
    {
        var p = _armorPieces[_selectedArmor];
        p.ThicknessMm = mm;
        if (p.MirrorPartner >= 0 && p.MirrorPartner < _armorPieces.Count)
            _armorPieces[p.MirrorPartner].ThicknessMm = mm;
        SetStatus($"{p.Name} thickness -> {mm:0.#} mm ({p.MaterialId})");
    }

    private void StickArmorPiece()
    {
        if (!_view.Preview.IsAlive()) return;
        var spec = ArmorPalette[_paletteIdx];
        if (spec.Zones != ArmorZoneFlags.None && !_armorPiecesSys.CanEquipZones(_view.Preview, spec.Zones))
        {
            SetStatus($"Zone conflict: {spec.Name} overlaps occupied sub-zones ({_armorPiecesSys.OccupiedZonesOf(_view.Preview) & spec.Zones})!");
            return;
        }

        int idxA = SpawnArmorPieceOnMannequin(spec.Name, spec.Shape, spec.Bone, spec.Zones, spec.BoneOffset, spec.HalfExtents, spec.Mm, spec.Color);

        if (_mirrorSymmetry && (spec.Bone.EndsWith(".L", StringComparison.Ordinal) || spec.Bone.EndsWith(".R", StringComparison.Ordinal)))
        {
            string mirrorBone = spec.Bone.EndsWith(".L", StringComparison.Ordinal) ? spec.Bone[..^2] + ".R" : spec.Bone[..^2] + ".L";
            ArmorZoneFlags mirrorZone = spec.Zones switch
            {
                ArmorZoneFlags.ShoulderL => ArmorZoneFlags.ShoulderR,
                ArmorZoneFlags.ArmL => ArmorZoneFlags.ArmR,
                ArmorZoneFlags.LegL => ArmorZoneFlags.LegR,
                _ => spec.Zones
            };
            int idxB = SpawnArmorPieceOnMannequin(spec.Name + " (R)", spec.Shape, mirrorBone, mirrorZone, spec.BoneOffset with { X = -spec.BoneOffset.X }, spec.HalfExtents, spec.Mm, spec.Color);
            _armorPieces[idxA].MirrorPartner = idxB;
            _armorPieces[idxB].MirrorPartner = idxA;
        }

        _selectedArmor = idxA;
        SetStatus($"Stuck 3D {spec.Name} onto {spec.Bone} ({spec.Mm:0}mm Steel).");
    }

    private int SpawnArmorPieceOnMannequin(string name, string shape, string bone, ArmorZoneFlags zones, Vector3 boneOffset, Vector3 halfExtents, float mm, Vector4 color)
    {
        var panel = new ArmorPanelDefinition
        {
            Name = name,
            Position = Vector3.Zero,
            Rotation = Quaternion.Identity,
            Size = new Vector2(halfExtents.X * 2f, halfExtents.Y * 2f),
            Color = color,
            Layers = [new ArmorLayerDefinition { Material = "MildSteel", ThicknessMm = mm }]
        };
        var part = new ArmorHarnessPart
        {
            Name = name,
            Shape = shape,
            Bone = bone,
            Offset = boneOffset,
            Rotation = Quaternion.Identity,
            Scale = Vector3.One,
            Panels = [panel]
        };

        Entity live = _armorPiecesSys.EquipHarnessPart(_view.Preview, part);
        if (live.IsAlive() && live.Has<ArmorPieceComponent>())
            live.Get<ArmorPieceComponent>().OccupiedZones = zones;

        _armorPieces.Add(new StuckArmorPiece
        {
            Name = name,
            Shape = shape,
            Bone = bone,
            Zones = zones,
            BoneOffset = boneOffset,
            BaseHalfExtents = halfExtents,
            ThicknessMm = mm,
            Color = color,
            LivePiece = live
        });
        return _armorPieces.Count - 1;
    }

    private void RemoveSelectedArmorPiece()
    {
        if (_selectedArmor < 0 || _selectedArmor >= _armorPieces.Count) return;
        var rem = _armorPieces[_selectedArmor];
        int partnerIdx = rem.MirrorPartner;

        if (rem.LivePiece.IsAlive()) { _armorPiecesSys.Unequip(rem.LivePiece); DespawnEntity(rem.LivePiece); }

        if (_mirrorSymmetry && partnerIdx >= 0 && partnerIdx < _armorPieces.Count && partnerIdx != _selectedArmor)
        {
            var partner = _armorPieces[partnerIdx];
            if (partner.LivePiece.IsAlive()) { _armorPiecesSys.Unequip(partner.LivePiece); DespawnEntity(partner.LivePiece); }
            int hi = Math.Max(_selectedArmor, partnerIdx);
            int lo = Math.Min(_selectedArmor, partnerIdx);
            _armorPieces.RemoveAt(hi);
            _armorPieces.RemoveAt(lo);
            ReindexMirrorsAfterRemoval(hi);
            ReindexMirrorsAfterRemoval(lo);
            SetStatus($"Removed {rem.Name} and mirrored partner.");
        }
        else
        {
            if (partnerIdx >= 0 && partnerIdx < _armorPieces.Count)
                _armorPieces[partnerIdx].MirrorPartner = -1;
            _armorPieces.RemoveAt(_selectedArmor);
            ReindexMirrorsAfterRemoval(_selectedArmor);
            SetStatus($"Removed {rem.Name}.");
        }

        _selectedArmor = Math.Min(_selectedArmor, _armorPieces.Count - 1);
    }

    private void ReindexMirrorsAfterRemoval(int removedIdx)
    {
        for (int i = 0; i < _armorPieces.Count; i++)
        {
            if (_armorPieces[i].MirrorPartner == removedIdx) _armorPieces[i].MirrorPartner = -1;
            else if (_armorPieces[i].MirrorPartner > removedIdx) _armorPieces[i].MirrorPartner--;
        }
    }

    private void ApplyMannequinPose()
    {
        if (!_view.Preview.IsAlive()) return;
        var bones = SkeletonHierarchy.BoneMap(_view.Preview);
        void SetBoneRot(string name, Quaternion q)
        {
            if (bones.TryGetValue(name, out var b) && b.IsAlive() && b.Has<TransformComponent>())
            {
                ref var t = ref b.Get<TransformComponent>();
                t.Rotation = Quaternion.Normalize(q);
                t.WorldMatrix = SkeletonHierarchy.ComputeWorldMatrix(b);
            }
        }

        switch (_poseIdx)
        {
            case 0: // Idle
                SetBoneRot("spine", Quaternion.Identity);
                SetBoneRot("UpperArm.L", Quaternion.Identity);
                SetBoneRot("UpperArm.R", Quaternion.Identity);
                SetBoneRot("Thigh.L", Quaternion.Identity);
                SetBoneRot("Thigh.R", Quaternion.Identity);
                break;
            case 1: // Aim
                SetBoneRot("spine", Quaternion.CreateFromYawPitchRoll(0.25f, 0.06f, 0f));
                SetBoneRot("UpperArm.R", Quaternion.CreateFromYawPitchRoll(0f, -1.15f, -0.25f));
                SetBoneRot("UpperArm.L", Quaternion.CreateFromYawPitchRoll(0.35f, -1.05f, 0.25f));
                break;
            case 2: // Crouch
                SetBoneRot("spine", Quaternion.CreateFromYawPitchRoll(0f, 0.35f, 0f));
                SetBoneRot("Thigh.L", Quaternion.CreateFromYawPitchRoll(0f, -0.85f, 0f));
                SetBoneRot("Thigh.R", Quaternion.CreateFromYawPitchRoll(0f, -0.85f, 0f));
                break;
            case 3: // Sprint
                SetBoneRot("spine", Quaternion.CreateFromYawPitchRoll(0f, 0.28f, 0f));
                SetBoneRot("Thigh.L", Quaternion.CreateFromYawPitchRoll(0f, -0.55f, 0f));
                SetBoneRot("Thigh.R", Quaternion.CreateFromYawPitchRoll(0f, 0.45f, 0f));
                SetBoneRot("UpperArm.L", Quaternion.CreateFromYawPitchRoll(0f, 0.55f, 0f));
                SetBoneRot("UpperArm.R", Quaternion.CreateFromYawPitchRoll(0f, -0.65f, 0f));
                break;
        }
    }

    /// <summary>Everything a save would write, to see whether anything changed since the last one.</summary>
    private string Pieces() => string.Join('\n', _armorPieces.Select(p => $"{p.Name} {p.Shape} {p.Bone} {p.BoneOffset} {p.Rotation} {p.Scale} {p.MaterialId} {p.ThicknessMm} {p.Color}"));

    private void SaveArmorHarness()
    {
        string typedName = ReadLiveName();
        var harness = new ArmorHarnessPrototype
        {
            ID = typedName,
            Name = typedName,
            Skeleton = "PlayerEntity"
        };
        foreach (var p in _armorPieces)
        {
            harness.Parts.Add(new ArmorHarnessPart
            {
                Name = p.Name,
                Shape = p.Shape,
                Bone = p.Bone,
                Offset = p.BoneOffset,
                Rotation = p.Rotation,
                Scale = p.Scale,
                SymmetryGroup = p.MirrorPartner >= 0 ? 1 : 0,
                Panels =
                [
                    new ArmorPanelDefinition
                    {
                        Name = p.Name,
                        Size = new Vector2(p.BaseHalfExtents.X * 2f, p.BaseHalfExtents.Y * 2f),
                        Color = p.Color,
                        Layers = [new ArmorLayerDefinition { Material = p.MaterialId, ThicknessMm = p.ThicknessMm }]
                    }
                ]
            });
        }
        string path = ArmorHarnessAuthoring.Save(harness);
        _savedPieces = Pieces();
        SetStatus($"Saved Armor Harness '{typedName}' ({_armorPieces.Count} 3D pieces) -> {Path.GetFileName(path)}");
    }

    private void HandleInput()
    {
        if (!Input.IsKeyboardCapturedByUi)
        {
            if (Input.IsKeyPressedRaw(Key.Escape))
                HandleAction("aw:close");
            else if (Input.IsKeyPressedRaw(Key.Delete) || Input.IsKeyPressedRaw(Key.Backspace))
                RemoveSelectedArmorPiece();
            else if (Input.IsKeyPressedRaw(Key.X))
                HandleAction("aw:mirror");
        }

        if (!_view.Camera.IsAlive()) return;

        bool gizmoUsed = false;
        if (_selectedArmor >= 0 && _selectedArmor < _armorPieces.Count)
        {
            var p = _armorPieces[_selectedArmor];
            if (p.LivePiece.IsAlive() && p.LivePiece.Has<ArmorPieceComponent>() && p.LivePiece.Has<TransformComponent>())
            {
                var t = p.LivePiece.Get<TransformComponent>();
                Vector3D<double> worldPos = t.Position;
                Quaternion rot = p.Rotation;
                Vector3 scl = p.Scale;
                Vector3D<double> eye = _view.Camera.Get<TransformComponent>().Position;

                if (Gizmo.Update(ref worldPos, ref rot, ref scl, eye, !Input.IsMouseCapturedByUi))
                {
                    gizmoUsed = true;
                    Vector3 delta = (worldPos - t.Position).ToFloat();
                    p.BoneOffset += delta;
                    p.Rotation = rot;
                    p.Scale = Vector3.Max(scl, new Vector3(0.15f));
                    SyncStuckPieceToComponent(p);

                    if (p.MirrorPartner >= 0 && p.MirrorPartner < _armorPieces.Count)
                    {
                        var m = _armorPieces[p.MirrorPartner];
                        m.BoneOffset = p.BoneOffset with { X = -p.BoneOffset.X };
                        m.Rotation = new Quaternion(p.Rotation.X, -p.Rotation.Y, -p.Rotation.Z, p.Rotation.W);
                        m.Scale = p.Scale;
                        SyncStuckPieceToComponent(m);
                    }
                    _uiDirty = true;
                }
            }
        }

        // Click any placed armor piece in the 3D viewport to select it directly
        if (!gizmoUsed && !Gizmo.Dragging && !Input.IsMouseCapturedByUi && Input.IsMouseButtonPressed(MouseButton.Left)
            && _armorPieces.Count > 0 && EditorViewport.TryMouseRay(out var rayOrigin, out var rayDir))
        {
            int bestIdx = -1;
            float bestDist = float.MaxValue;
            for (int i = 0; i < _armorPieces.Count; i++)
            {
                var p = _armorPieces[i];
                if (!p.LivePiece.IsAlive() || !p.LivePiece.Has<TransformComponent>()) continue;
                var lt = p.LivePiece.Get<TransformComponent>();
                Vector3 center = (lt.Position - rayOrigin).ToFloat();
                float proj = Vector3.Dot(center, rayDir);
                if (proj <= 0.05f) continue;
                float radius = (p.BaseHalfExtents * p.Scale).Length() + 0.04f;
                float perpSq = (center - rayDir * proj).LengthSquared();
                if (perpSq <= radius * radius && proj < bestDist)
                {
                    bestDist = proj;
                    bestIdx = i;
                }
            }
            if (bestIdx >= 0)
            {
                _selectedArmor = bestIdx;
                SetStatus($"Selected {_armorPieces[bestIdx].Name} on {_armorPieces[bestIdx].Bone}.");
            }
        }
    }

    private static void SyncStuckPieceToComponent(StuckArmorPiece p)
    {
        if (!p.LivePiece.IsAlive() || !p.LivePiece.Has<ArmorPieceComponent>()) return;
        ref var ap = ref p.LivePiece.Get<ArmorPieceComponent>();
        ap.Offset = p.BoneOffset;
        ap.WornOffset = p.BoneOffset;
        ap.Rotation = p.Rotation;
        ap.WornRotation = p.Rotation;
        ap.WornScale = p.Scale;
    }

    private void DrawOverlay()
    {
        if (!_overlay.IsAlive() || !_view.Camera.IsAlive()) return;
        _view.BeginDots(_overlay);

        for (int i = 0; i < _armorPieces.Count; i++)
        {
            var p = _armorPieces[i];
            if (!p.LivePiece.IsAlive() || !p.LivePiece.Has<TransformComponent>()) continue;
            var lt = p.LivePiece.Get<TransformComponent>();
            var col = i == _selectedArmor ? SelectedColor : HullColor;
            DrawWireBox(lt.Position, lt.Rotation, p.BaseHalfExtents * p.Scale, col, i == _selectedArmor ? 2.4f : 1.2f);
        }
        if (_selectedArmor >= 0 && _selectedArmor < _armorPieces.Count && _armorPieces[_selectedArmor].LivePiece.IsAlive())
        {
            var lt = _armorPieces[_selectedArmor].LivePiece.Get<TransformComponent>();
            Gizmo.Draw(_view.Pen, lt.Position, lt.Rotation, _view.Camera.Get<TransformComponent>().Position);
        }
    }

    private void DrawWireBox(Vector3D<double> center, Quaternion rot, Vector3 half, Vector4 color, float width)
    {
        Vector3D<double> C(float sx, float sy, float sz) =>
            center + Vector3.Transform(new Vector3(sx * half.X, sy * half.Y, sz * half.Z), rot).ToDouble();
        var c000 = C(-1, -1, -1); var c100 = C(1, -1, -1); var c110 = C(1, 1, -1); var c010 = C(-1, 1, -1);
        var c001 = C(-1, -1,  1); var c101 = C(1, -1,  1); var c111 = C(1, 1,  1); var c011 = C(-1, 1,  1);
        _view.Pen.Line(c000, c100, color, width); _view.Pen.Line(c100, c110, color, width);
        _view.Pen.Line(c110, c010, color, width); _view.Pen.Line(c010, c000, color, width);
        _view.Pen.Line(c001, c101, color, width); _view.Pen.Line(c101, c111, color, width);
        _view.Pen.Line(c111, c011, color, width); _view.Pen.Line(c011, c001, color, width);
        _view.Pen.Line(c000, c001, color, width); _view.Pen.Line(c100, c101, color, width);
        _view.Pen.Line(c110, c111, color, width); _view.Pen.Line(c010, c011, color, width);
    }

    private void RefreshUi()
    {
        _uiDirty = false;
        SetText(_statusLabel, _statusText);
        SetText(_stickBtn, $"Stick {ArmorPalette[_paletteIdx].Name}");
        SetText(_poseBtn, $"Pose Preview: {PoseNames[_poseIdx]}");
        SetText(_mirrorBtn, _mirrorSymmetry ? "Mirror Symmetry: 2x (X)" : "Mirror Symmetry: 1x (X)");
        var occ = _view.Preview.IsAlive() ? _armorPiecesSys.OccupiedZonesOf(_view.Preview) : ArmorZoneFlags.None;
        SetText(_summaryLabel, $"3D Pieces: {_armorPieces.Count} | Zones: {occ}");

        if (_selectedArmor >= 0 && _selectedArmor < _armorPieces.Count)
        {
            var p = _armorPieces[_selectedArmor];
            SetText(_selectedLabel, $"Selected: {p.Name} ({p.Bone})");
            SetText(_materialBtn, $"Material: {p.MaterialId}");
            if (_interaction.FocusedWidget != _thickInput)
                SetText(_thickInput, $"{p.ThicknessMm:0.#}");
            if (_interaction.FocusedWidget != _scaleInput)
            {
                var s = p.Scale;
                SetText(_scaleInput, MathF.Abs(s.X - s.Y) < 0.01f && MathF.Abs(s.Y - s.Z) < 0.01f
                    ? $"{s.X:0.##}" : $"{s.X:0.##},{s.Y:0.##},{s.Z:0.##}");
            }
        }
        else
        {
            SetText(_selectedLabel, "Selected: (none — click piece)");
            SetText(_materialBtn, "Material: Steel");
        }

        for (int i = 0; i < _paletteSlots.Length; i++)
        {
            Entity w = _paletteSlots[i];
            if (!w.IsAlive()) continue;
            bool show = i < ArmorPalette.Length;
            if (w.Has<WidgetComponent>()) w.Get<WidgetComponent>().Visible = show;
            if (show)
            {
                var spec = ArmorPalette[i];
                SetText(w, i == _paletteIdx ? $"> {spec.Name} ({spec.Mm:0}mm)" : $"{spec.Name} ({spec.Mm:0}mm)");
            }
        }

        SetText(_equippedTitle, $"EQUIPPED ({_armorPieces.Count})");
        for (int i = 0; i < _equippedSlots.Length; i++)
        {
            Entity w = _equippedSlots[i];
            if (!w.IsAlive()) continue;
            bool show = i < _armorPieces.Count;
            if (w.Has<WidgetComponent>()) w.Get<WidgetComponent>().Visible = show;
            if (show)
            {
                var p = _armorPieces[i];
                string prefix = i == _selectedArmor ? "> " : "";
                SetText(w, $"{prefix}{p.Name} [{p.MaterialId} {p.ThicknessMm:0}mm]");
            }
        }
    }

    private string ReadLiveName()
    {
        string raw = _nameInput.IsAlive() && _nameInput.Has<WidgetTextComponent>()
            ? _nameInput.Get<WidgetTextComponent>().Text ?? string.Empty
            : _harnessName;
        string clean = SanitizeId(raw);
        if (clean.Length == 0) clean = "CustomArmorHarness";
        _harnessName = clean;
        return clean;
    }

    private static string SanitizeId(string raw)
    {
        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (char c in raw.Trim())
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-') sb.Append(c);
            else if (c == ' ') sb.Append('_');
        return sb.ToString();
    }

    private static bool TryParseScale(string raw, out Vector3 scale)
    {
        scale = Vector3.One;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var parts = raw.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        var inv = CultureInfo.InvariantCulture;
        if (parts.Length == 1 && float.TryParse(parts[0], NumberStyles.Float, inv, out float u) && u > 0f)
        {
            scale = new Vector3(u);
            return true;
        }
        if (parts.Length >= 3
            && float.TryParse(parts[0], NumberStyles.Float, inv, out float sx) && sx > 0f
            && float.TryParse(parts[1], NumberStyles.Float, inv, out float sy) && sy > 0f
            && float.TryParse(parts[2], NumberStyles.Float, inv, out float sz) && sz > 0f)
        {
            scale = new Vector3(sx, sy, sz);
            return true;
        }
        return false;
    }

    private void SetStatus(string text) { _statusText = text; _uiDirty = true; }

    private static void SetText(Entity w, string text)
    {
        if (w.IsAlive() && w.Has<WidgetTextComponent>())
            w.Get<WidgetTextComponent>().Text = text;
    }
}
