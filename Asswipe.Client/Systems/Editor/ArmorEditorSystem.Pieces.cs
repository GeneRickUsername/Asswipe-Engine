using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.YAML;
using Silk.NET.Input;
using Silk.NET.Maths;
using PieceRow = Asswipe.Client.Systems.UI.PropertyTable.Row;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Armor Editor, pieces mode (the default): armor as standalone entities, edited with no character loaded. A piece is
/// any entity prototype with an <see cref="ArmorPieceComponent"/> (a helmet, a belt, a breastplate, a chitin plate): its
/// own model (LoadMesh: a mesh or a skinned mesh) is shown at the stage as it is, and its panels (flat plates with a
/// position, rotation and size in the piece's frame, each an <see cref="ArmorPlateDefinition"/> with its own layers) are
/// drawn over it as wireframe boxes, as thick as their layers.
///
/// <para>A piece has 0..N panels. "+ Panel" adds one (at the clicked point, facing out), clicking a panel selects it, the
/// gizmo moves and turns it, "Scale -/+" and the Width / Height / Scale rows size it, Mirror copies it across the piece's
/// X = 0 plane, and the plate / layer controls on the left edit its layers. "Test hit" shoots the selected round from the
/// camera through the panels at the clicked point. Save rewrites only the ArmorPiece block of the piece's file.</para>
///
/// <para>The piece frame is the frame of the armor socket it is worn at (see InventorySocket): pieces made for the same
/// socket share it, so one socket fit seats every one of them. The piece's own bone and fit (the "Default fit" rows) are
/// only used when no inventory socket places it.</para>
///
/// <para>"Import / new" takes the id typed in the field: an existing piece is loaded; any other entity prototype gets an
/// ArmorPiece component added to it (Save appends it to that entity's file); an unknown id starts a new piece that Save
/// writes to <c>Assets/Prototypes/Armor/Pieces/&lt;id&gt;.yml</c>. "Edit: profile" switches to the armor profile mode,
/// the only one that loads a character (plates on its bone colliders).</para>
/// </summary>
public sealed partial class ArmorEditorSystem
{
    [Dependency] private ArmorPieceSystem _pieces = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    private static readonly Vector4 PanelColor = new(1.0f, 0.55f, 0.15f, 1.0f);
    private static readonly Vector4 OtherPanelColor = new(0.3f, 0.95f, 0.5f, 0.75f);
    private static readonly Vector4 HoverPanelColor = new(1.0f, 0.3f, 0.25f, 1.0f);

    /// <summary>The piece floats this high above the stage (clear of the floor).</summary>
    public const float PieceLift = 1.2f;

    private bool _pieceMode = true;
    private readonly List<string> _pieceIds = new();
    private int _pieceIndex = -1;
    private string _pieceId = string.Empty;
    private Entity _piece = Entity.Null;
    private int _panel = -1;
    private bool _pieceDirty;
    private PropertyTable? _pieceTable;
    private readonly List<PieceRow> _pieceRows = new();
    private int _pieceRow;
    private Entity _pieceLabel, _pieceInput, _pieceSummary, _pieceTableWidget, _modeButton, _gizmoSpaceButton;
    private readonly List<Entity> _profileOnly = new();
    private readonly List<ArmorPanelHit> _panelHits = new();
    private int _hoverPanel = -1;

    /// <summary>Moves and turns the selected panel (pieces mode).</summary>
    /// <summary>
    /// Moves, turns and scales the selected panel: the X / Y handles set its width and height (metres), the ring both.
    /// There is no Z handle: a panel's thickness comes from its material layers.
    /// </summary>
    public TransformGizmo Gizmo { get; } = new() { ShowScale = true, ScaleAxes = 0b011, ScaleSnap = 0.005f, MinScale = 0.01f };
    public int HoveredPanel => _hoverPanel;
    public Vector3D<double> CameraPosition => SkeletonHierarchy.IsAlive(_view.Camera) ? _view.Camera.Get<TransformComponent>().Position : PreviewOrigin;

    /// <summary>Where the piece's frame sits: above the stage in pieces mode, beside the character in profile mode.</summary>
    public Vector3D<double> PieceOrigin => _view.Origin + new Vector3D<double>(_pieceMode ? 0.0 : 0.9, PieceLift, 0.0);

    public bool PieceMode => _pieceMode;
    public Entity PieceEntity => _piece;
    public string PieceId => _pieceId;
    public int SelectedPanel => _panel;
    public bool PieceDirty => _pieceDirty;
    public IReadOnlyList<PieceRow> PieceRows => _pieceRows;
    public PropertyTable? PieceTable => _pieceTable;

    /// <summary>Scrolls the piece table to the named row and selects it (tests / console).</summary>
    public bool RevealPieceRow(string name)
    {
        int i = _pieceRows.FindIndex(r => r.Name == name);
        if (i < 0 || _pieceTable == null) return false;
        _pieceRow = i;
        _pieceTable.Reveal(i);
        _uiDirty = true;
        return true;
    }

    private ref ArmorPieceComponent Piece => ref _piece.Get<ArmorPieceComponent>();
    private bool HasPiece => SkeletonHierarchy.IsAlive(_piece) && _piece.Has<ArmorPieceComponent>();

    private ArmorPanelDefinition? CurrentPanel =>
        HasPiece && _panel >= 0 && _panel < Piece.Panels.Count ? Piece.Panels[_panel] : null;

    private static bool IsPieceAction(string action) => action.StartsWith("armp:", StringComparison.Ordinal);

    // =====================================================================================================
    // Attach / detach
    // =====================================================================================================

    private void AttachPieces(Entity root)
    {
        _pieceLabel = Proto.FindWidget(root, "PieceLabel");
        _pieceInput = Proto.FindWidget(root, "PieceIdInput");
        _pieceSummary = Proto.FindWidget(root, "PieceSummary");
        _pieceTableWidget = Proto.FindWidget(root, "PieceTable");
        _modeButton = Proto.FindWidget(root, "ModeButton");
        _gizmoSpaceButton = Proto.FindWidget(root, "GizmoSpaceButton");
        _profileOnly.Clear();
        for (int i = 1; Proto.FindWidget(root, "ProfileOnly" + i) is var w && w != Entity.Null; i++) _profileOnly.Add(w);
        (_pieceTable ??= new PropertyTable(Proto, "armp", visibleRows: 5, nameWidth: 110f, valueWidth: 112f)).Detach();
        RefreshPieceList(null);
        if (!HasPiece && _pieceIds.Count > 0) LoadPiece(_pieceIds[0]);
    }

    private void DetachPieces()
    {
        DropPiece();
        _pieceTable?.Detach();
        _pieceLabel = _pieceInput = _pieceSummary = _pieceTableWidget = _modeButton = _gizmoSpaceButton = Entity.Null;
        _profileOnly.Clear();
        _pieceMode = true; // the editor always opens on pieces
    }

    private void DropPiece()
    {
        if (SkeletonHierarchy.IsAlive(_piece))
        {
            _pieces.Unequip(_piece);
            DespawnEntity(_piece);
        }
        _piece = Entity.Null;
        _panel = -1;
    }

    /// <summary>Entity prototypes that carry an ArmorPiece component.</summary>
    private void RefreshPieceList(string? include)
    {
        _pieceIds.Clear();
        foreach (var id in Proto.EntityPrototypeIds.ToList())
        {
            var proto = Proto.TryGetEntityPrototype(id);
            if (proto != null && proto.Components.Keys.Any(k => string.Equals(k, ArmorPieceAuthoring.ComponentName, StringComparison.OrdinalIgnoreCase)))
                _pieceIds.Add(id);
        }
        if (include != null && !_pieceIds.Contains(include)) _pieceIds.Add(include);
        _pieceIds.Sort(StringComparer.OrdinalIgnoreCase);
        _pieceIndex = _pieceIds.IndexOf(_pieceId);
    }

    /// <summary>Keeps the piece standing on its own at <see cref="PieceOrigin"/> (never worn in the editor).</summary>
    private void UpdatePieces()
    {
        if (!HasPiece) return;
        ref var p = ref Piece;
        if (p.Wearer != Entity.Null) _pieces.Unequip(_piece);
        p.HidePanelBoxes = _pieceMode; // pieces mode draws them as wireframes
        if (p.Integrity == null || p.Integrity.Length != p.Panels.Count) p.Integrity = Enumerable.Repeat(1f, p.Panels.Count).ToArray();
        ref var t = ref _piece.Get<TransformComponent>();
        t.Position = PieceOrigin;
        t.Rotation = Quaternion.Identity;
        t.Scale = Vector3.One;
        t.WorldMatrix = t.LocalMatrix;
    }

    /// <summary>Resets integrity to the panel count (after panel-list edits).</summary>
    private void Rewear()
    {
        if (!HasPiece) return;
        Piece.Integrity = Enumerable.Repeat(1f, Piece.Panels.Count).ToArray();
    }

    /// <summary>Points the camera at the piece's panels (or its origin when it has none).</summary>
    public void FramePiece()
    {
        Vector3 min = new(-0.1f), max = new(0.1f);
        if (HasPiece && Piece.Panels.Count > 0)
        {
            min = new Vector3(float.MaxValue);
            max = new Vector3(float.MinValue);
            foreach (var panel in Piece.Panels)
            {
                Vector3 h = new(MathF.Abs(panel.Size.X) * 0.5f, MathF.Abs(panel.Size.Y) * 0.5f, 0f);
                for (int k = 0; k < 4; k++)
                {
                    var c = panel.Position + Vector3.Transform(new Vector3((k & 1) != 0 ? h.X : -h.X, (k & 2) != 0 ? h.Y : -h.Y, 0f), panel.SafeRotation);
                    min = Vector3.Min(min, c);
                    max = Vector3.Max(max, c);
                }
            }
        }
        _view.FocusOffset = (PieceOrigin - _view.Origin).ToFloat() + (min + max) * 0.5f;
        _view.Distance = Math.Clamp((max - min).Length() * 2.4f, 0.5f, 6f);
        _view.Yaw = 0.6f;
        _view.Pitch = 0.3f;
    }

    // =====================================================================================================
    // Load / import / save
    // =====================================================================================================

    /// <summary>
    /// Loads piece <paramref name="id"/>: an existing piece prototype, any other entity prototype (gets an ArmorPiece added),
    /// or a new id. Returns false for an invalid id.
    /// </summary>
    public bool LoadPiece(string id)
    {
        id = id.Trim();
        if (!PrototypeFileWriter.IsValidId(id)) { SetStatus("Piece ids may use letters, digits, '_', '-' and '.'."); return false; }
        DropPiece();

        var proto = Proto.TryGetEntityPrototype(id);
        bool isPiece = proto != null && proto.Components.Keys.Any(k => string.Equals(k, ArmorPieceAuthoring.ComponentName, StringComparison.OrdinalIgnoreCase));
        ArmorPieceComponent authored;
        LoadMeshComponent? model = null;
        string how;
        // Spawn a throwaway copy to read the authored component (prototype inheritance included) and the model, then edit
        // a bare entity with just those: the prototype's physics or gameplay components stay out of the editor.
        var probe = proto != null ? Proto.SpawnFromPrototype(id) : Entity.Null;
        bool alive = SkeletonHierarchy.IsAlive(probe);
        if (alive && probe.Has<LoadMeshComponent>() && !string.IsNullOrEmpty(probe.Get<LoadMeshComponent>().MeshPath)) model = probe.Get<LoadMeshComponent>();
        if (isPiece)
        {
            authored = alive && probe.Has<ArmorPieceComponent>() ? ArmorPieceAuthoring.Clone(probe.Get<ArmorPieceComponent>()) : new ArmorPieceComponent();
            how = $"Piece '{id}': {authored.Panels.Count} panels{(model is { } m ? $", model {Path.GetFileName(m.MeshPath)}" : ", no model")}.";
        }
        else
        {
            authored = new ArmorPieceComponent { Name = id, Bone = "chest", Socket = "Torso" };
            how = proto != null
                ? $"'{id}' is an entity without armor: it gets an ArmorPiece component. Add panels, then Save writes it into its file."
                : $"'{id}' is new: add panels, then Save writes Armor/Pieces/{id}.yml.";
        }
        if (alive) DespawnEntity(probe);
        if (string.IsNullOrEmpty(authored.Name)) authored.Name = id;
        authored.HidePanelBoxes = _pieceMode;
        authored.Integrity = Enumerable.Repeat(1f, authored.Panels.Count).ToArray();

        _piece = SpawnEntity();
        AddComponent(_piece, new TransformComponent { Position = PieceOrigin, Rotation = Quaternion.Identity, Scale = Vector3.One });
        _piece.Get<TransformComponent>().WorldMatrix = _piece.Get<TransformComponent>().LocalMatrix;
        AddComponent(_piece, new TransformDirtyComponent());
        AddComponent(_piece, authored);
        if (model is { } mesh) AddComponent(_piece, mesh);
        _pieceId = id;
        _panel = authored.Panels.Count > 0 ? 0 : -1;
        _layer = 0;
        _pieceDirty = !isPiece;
        _testPoint = null;
        RefreshPieceList(isPiece ? null : id);
        if (_pieceMode) FramePiece();
        SetText(_pieceInput, id);
        RebuildPieceRows();
        if (_pieceMode) RebuildProps();
        SetStatus(how);
        return true;
    }

    public void SavePiece()
    {
        if (!HasPiece) { SetStatus("Load or create a piece first."); return; }
        try
        {
            string path = ArmorPieceAuthoring.Save(_pieceId, Piece, out _);
            Proto.RegisterEntityText(File.ReadAllText(path));
            _pieceDirty = false;
            RefreshPieceList(null);
            float mass = Piece.Panels.Sum(p => ArmorPieceAuthoring.PanelMassKg(p, _damage.Material));
            SetStatus($"Saved piece '{_pieceId}' ({Piece.Panels.Count} panels, ~{mass:0.0} kg) to {path}");
        }
        catch (Exception ex)
        {
            LogError($"Saving armor piece '{_pieceId}' failed: {ex.Message}");
            SetStatus($"Save failed: {ex.Message}");
        }
    }

    // =====================================================================================================
    // Actions
    // =====================================================================================================

    /// <summary>Piece-mode actions. Returns true if the action was handled here.</summary>
    private bool HandlePieces(string action, Entity widget, string text)
    {
        if (IsPieceAction(action))
        {
            if (_pieceTable != null && _pieceTable.TryHandle(action, widget, text, _pieceRows, out int row, out bool changed))
            {
                string name = _pieceRows[row].Name;
                _pieceRow = row;
                if (changed)
                {
                    _pieceDirty = true;
                    RebuildPieceRows();
                    _pieceRow = Math.Max(0, _pieceRows.FindIndex(r => r.Name == name));
                }
            }
            return true;
        }

        switch (action)
        {
            case "arm:mode":
                SetPieceMode(!_pieceMode);
                return true;
            case "arm:piece-prev":
            case "arm:piece-next":
                if (_pieceIds.Count == 0) { SetStatus("No armor piece prototypes yet: type an id and press Import / new."); return true; }
                _pieceIndex = ((_pieceIndex < 0 ? 0 : _pieceIndex) + Dir(action) + _pieceIds.Count) % _pieceIds.Count;
                LoadPiece(_pieceIds[_pieceIndex]);
                return true;
            case "arm:piece-import":
            {
                string id = (text.Length > 0 ? text : GetText(_pieceInput)).Trim();
                if (id.Length == 0) { SetStatus("Type an entity id to import, or a new piece id."); return true; }
                if (LoadPiece(id) && !_pieceMode)
                {
                    string status = _statusText;
                    SetPieceMode(true);
                    SetStatus(status);
                }
                return true;
            }
            case "arm:piece-focus":
                FramePiece();
                return true;
            case "arm:panel-scale-dec":
            case "arm:panel-scale-inc":
                ScalePanel(action.EndsWith("inc") ? (_coarse ? 1.25f : 1.1f) : 1f / (_coarse ? 1.25f : 1.1f));
                return true;
            case "arm:gizmo-space":
                Gizmo.Local = !Gizmo.Local;
                SetStatus(Gizmo.Local ? "Gizmo axes follow the panel." : "Gizmo axes follow the piece frame.");
                return true;
            case "arm:piece-save":
                SavePiece();
                return true;
            case "arm:panel-add":
                AddPanel();
                return true;
            case "arm:panel-remove":
                RemovePanel();
                return true;
            case "arm:panel-mirror":
                MirrorPanel();
                return true;
        }

        if (!_pieceMode) return false;
        // In pieces mode the plate controls act on panels.
        switch (action)
        {
            case "arm:plate-prev":
            case "arm:plate-next":
                if (!HasPiece || Piece.Panels.Count == 0) return true;
                SelectPanel(((_panel < 0 ? 0 : _panel) + Dir(action) + Piece.Panels.Count) % Piece.Panels.Count);
                return true;
            case "arm:plate-add": AddPanel(); return true;
            case "arm:plate-remove": RemovePanel(); return true;
            case "arm:plate-mirror": MirrorPanel(); return true;
            case "arm:plate-face": FacePanelAtCamera(); return true;
        }
        return false;
    }

    /// <summary>
    /// Pieces mode (no character: the piece stands alone, panels as wireframes) or profile mode (a character with its bone
    /// colliders, for armor profiles).
    /// </summary>
    public void SetPieceMode(bool on)
    {
        _pieceMode = on;
        _layer = 0;
        _testPoint = null;
        _resultText = string.Empty;
        if (on)
        {
            _view.DespawnPreview();
            _rigReady = false;
            _boneLookup.Clear();
            _bodyIndex = _hoveredBody = -1;
            _view.FocusOffset = new Vector3(0f, PieceLift, 0f);
        }
        else
        {
            string initial = _protoIds.Contains(_view.PreviewPrototype) ? _view.PreviewPrototype
                : _protoIds.Contains(DefaultPrototype) ? DefaultPrototype : _protoIds.FirstOrDefault() ?? string.Empty;
            if (initial.Length > 0) LoadPrototype(initial);
            _view.FocusOffset = new Vector3(0f, 1.0f, 0f);
            _view.Distance = 3.2f;
        }
        UpdatePieces();
        if (on) FramePiece();
        RebuildProps();
        RebuildPieceRows();
        SetStatus(on ? "Editing armor pieces: the piece on its own, its panels as wireframes. The plate and layer controls act on the selected panel."
                     : "Editing an armor profile (plates on a character's colliders).");
    }

    public void SelectPanel(int index)
    {
        _panel = HasPiece && index >= 0 && index < Piece.Panels.Count ? index : -1;
        _layer = 0;
        RebuildPieceRows();
        _uiDirty = true;
    }

    /// <summary>Piece frame (world) of the working piece, as it is worn now.</summary>
    private bool PieceFrame(out Vector3D<double> position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        if (!HasPiece) return false;
        ref var p = ref Piece;
        if (p.Wearer != Entity.Null && _pieces.TryWornPose(in p, out position, out rotation)) return true;
        ref var t = ref _piece.Get<TransformComponent>();
        position = t.Position;
        rotation = t.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(t.Rotation) : Quaternion.Identity;
        return true;
    }

    /// <summary>Adds a panel at the clicked test point facing out along its normal, or 12 cm in front of the piece.</summary>
    private void AddPanel()
    {
        if (!HasPiece) { SetStatus("Load or create a piece first."); return; }
        ref var p = ref Piece;
        var panel = new ArmorPanelDefinition
        {
            Name = $"Panel {p.Panels.Count + 1}",
            Position = new Vector3(0f, 0f, 0.12f),
            Size = new Vector2(0.18f, 0.18f),
            Order = 1,
            CoverageDegrees = 180f,
            Layers = { new ArmorLayerDefinition { Material = FirstMaterial(), ThicknessMm = 2f } }
        };
        if (CurrentPanel is { } from)
        {
            panel.Color = from.Color;
            panel.Layers = ArmorPieceAuthoring.Clone(from).Layers;
        }
        if (_testPoint is { } tp && PieceFrame(out var pos, out var rot))
        {
            var inv = Quaternion.Inverse(rot);
            panel.Position = Vector3.Transform((tp - pos).ToFloat(), inv) + Vector3.Transform(_testNormal, inv) * 0.01f;
            panel.Rotation = FromTo(Vector3.UnitZ, Vector3.Normalize(Vector3.Transform(_testNormal, inv)));
        }
        p.Panels.Add(panel);
        Rewear();
        SelectPanel(p.Panels.Count - 1);
        _pieceDirty = true;
        SetStatus(_testPoint != null ? $"Added '{panel.Name}' at the clicked point, facing out." : $"Added '{panel.Name}' in front of the piece.");
    }

    private void RemovePanel()
    {
        if (CurrentPanel is not { } panel) return;
        Piece.Panels.RemoveAt(_panel);
        Rewear();
        SelectPanel(Math.Min(_panel, Piece.Panels.Count - 1));
        _pieceDirty = true;
        SetStatus($"Removed '{panel.Name}'.");
    }

    /// <summary>Copies the selected panel across the piece's X = 0 plane (the piece frame's left/right).</summary>
    private void MirrorPanel()
    {
        if (CurrentPanel is not { } src) { SetStatus("Select a panel to mirror."); return; }
        var copy = ArmorPieceAuthoring.Clone(src);
        copy.Position = src.Position with { X = -src.Position.X };
        var q = src.SafeRotation;
        copy.Rotation = Quaternion.Normalize(new Quaternion(q.X, -q.Y, -q.Z, q.W)); // reflection across the YZ plane
        copy.Name = SwapSide(src.Name);
        if (copy.Name == src.Name) copy.Name += " (mirror)";
        ref var p = ref Piece;
        int existing = p.Panels.FindIndex(x => x.Name == copy.Name);
        if (existing >= 0) p.Panels[existing] = copy;
        else p.Panels.Add(copy);
        Rewear();
        SelectPanel(existing >= 0 ? existing : p.Panels.Count - 1);
        _pieceDirty = true;
        SetStatus($"Mirrored to '{copy.Name}'.");
    }

    private static string SwapSide(string name)
    {
        string Swap(string s, string a, string b) => s.Contains(a) ? s.Replace(a, b) : s.Contains(b) ? s.Replace(b, a) : s;
        string r = Swap(name, "Left", "Right");
        if (r == name) r = Swap(name, "left", "right");
        if (r == name) r = Swap(name, ".L", ".R");
        return r;
    }

    private void FacePanelAtCamera()
    {
        if (CurrentPanel is not { } panel || !PieceFrame(out _, out var rot)) { SetStatus("Select a panel."); return; }
        _view.Basis(out Vector3 forward, out _, out _);
        panel.Rotation = FromTo(Vector3.UnitZ, Vector3.Normalize(Vector3.Transform(-forward, Quaternion.Inverse(rot))));
        _pieceDirty = true;
        RebuildPieceRows();
        SetStatus($"'{panel.Name}' now faces the camera.");
    }

    /// <summary>Scales the selected panel's width and height by <paramref name="factor"/> about its centre.</summary>
    public void ScalePanel(float factor)
    {
        if (CurrentPanel is not { } panel) { SetStatus("Select a panel to scale."); return; }
        panel.Size = new Vector2(MathF.Max(0.01f, panel.Size.X * factor), MathF.Max(0.01f, panel.Size.Y * factor));
        _pieceDirty = true;
        _uiDirty = true;
        SetStatus($"'{panel.Name}' is {panel.Size.X * 100f:0.#} x {panel.Size.Y * 100f:0.#} cm.");
    }

    /// <summary>The gizmo moves / turns the selected panel; clicking a panel selects it and sets the test point.</summary>
    private void UpdatePieceGizmoAndPicking()
    {
        _hoverPanel = -1;
        if (!HasPiece || !PieceFrame(out var origin, out var prot)) return;
        var eye = CameraPosition;
        bool allow = !Input.IsMouseCapturedByUi;
        if (CurrentPanel is { } panel)
        {
            ArmorPieceSystem.PanelWorld(panel, origin, prot, out var pos, out var rot);
            var size = new Vector3(panel.Size.X, panel.Size.Y, 1f);
            if (Gizmo.Update(ref pos, ref rot, ref size, eye, allow))
            {
                if (Gizmo.Active >= TransformGizmo.Handle.ScaleX) SetPanelSize(size);
                else SetPanelWorld(pos, rot);
            }
            if (Gizmo.Dragging || Gizmo.Hover != TransformGizmo.Handle.None) return;
        }
        if (!allow || !EditorViewport.TryMouseRay(out var ro, out var rd)) return;
        if (!PickPanel(ro, rd, out var hit)) return;
        _hoverPanel = hit.Panel;
        if (Input.IsMouseButtonPressed(MouseButton.Left)) ClickPanel(ro, rd, hit);
    }

    /// <summary>Sets the selected panel's width and height (X, Y; metres), what a gizmo scale drag does.</summary>
    public bool SetPanelSize(Vector3 size)
    {
        if (CurrentPanel is not { } panel) return false;
        panel.Size = new Vector2(MathF.Max(0.01f, size.X), MathF.Max(0.01f, size.Y));
        _pieceDirty = true;
        _uiDirty = true;
        SetStatus($"'{panel.Name}' is {panel.Size.X * 100f:0.#} x {panel.Size.Y * 100f:0.#} cm.");
        return true;
    }

    /// <summary>Puts the selected panel at a world pose (what a gizmo drag does), stored in the piece's frame.</summary>
    public bool SetPanelWorld(Vector3D<double> position, Quaternion rotation)
    {
        if (CurrentPanel is not { } panel || !PieceFrame(out var origin, out var prot)) return false;
        var inv = Quaternion.Inverse(prot);
        panel.Position = Vector3.Transform((position - origin).ToFloat(), inv);
        panel.Rotation = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Normalize(rotation), inv));
        _pieceDirty = true;
        _uiDirty = true;
        return true;
    }

    /// <summary>The nearest panel of the working piece the ray enters.</summary>
    public bool PickPanel(Vector3D<double> origin, Vector3 direction, out ArmorPanelHit hit)
    {
        hit = default;
        _panelHits.Clear();
        if (!HasPiece) return false;
        _pieces.AddPanels(_piece, origin, direction, 1000f, _panelHits);
        if (_panelHits.Count == 0) return false;
        hit = _panelHits.MinBy(h => h.Distance);
        return true;
    }

    /// <summary>Selects the panel the ray hit and puts the test point where it entered (tests use this too).</summary>
    public void ClickPanel(Vector3D<double> origin, Vector3 direction, ArmorPanelHit hit)
    {
        SelectPanel(hit.Panel);
        _testPoint = origin + (Vector3.Normalize(direction) * hit.Distance).ToDouble();
        _testNormal = hit.Normal;
        SetStatus($"'{hit.Definition.Name}' selected.");
    }

    private static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        float d = Vector3.Dot(a, b);
        if (d > 0.9999f) return Quaternion.Identity;
        if (d < -0.9999f) return Quaternion.CreateFromAxisAngle(MathF.Abs(a.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY, MathF.PI);
        return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(a, b)), MathF.Acos(d)));
    }

    // =====================================================================================================
    // Rows
    // =====================================================================================================

    private static string Cm(float m) => (m * 100f).ToString("0.0", CultureInfo.InvariantCulture) + " cm";

    /// <summary>(yaw about Y, pitch about X, roll about Z) in degrees, matching Quaternion.CreateFromYawPitchRoll.</summary>
    public static Vector3 ToYawPitchRoll(Quaternion q)
    {
        q = q.LengthSquared() > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;
        float sinp = Math.Clamp(2f * (q.W * q.X - q.Y * q.Z), -1f, 1f);
        float pitch = MathF.Asin(sinp);
        float yaw = MathF.Atan2(2f * (q.W * q.Y + q.X * q.Z), 1f - 2f * (q.X * q.X + q.Y * q.Y));
        float roll = MathF.Atan2(2f * (q.W * q.Z + q.X * q.Y), 1f - 2f * (q.X * q.X + q.Z * q.Z));
        const float k = 180f / MathF.PI;
        return new Vector3(yaw * k, pitch * k, roll * k);
    }

    private static Quaternion FromYawPitchRoll(Vector3 ypr)
    {
        const float k = MathF.PI / 180f;
        return Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(ypr.X * k, ypr.Y * k, ypr.Z * k));
    }

    /// <summary>Three rows (yaw, pitch, roll) editing a rotation through a getter / setter.</summary>
    private void AngleRows(string prefix, Func<Quaternion> get, Action<Quaternion> set)
    {
        for (int axis = 0; axis < 3; axis++)
        {
            int a = axis;
            string label = a switch { 0 => "yaw (Y)", 1 => "pitch (X)", _ => "roll (Z)" };
            float Get() => a switch { 0 => ToYawPitchRoll(get()).X, 1 => ToYawPitchRoll(get()).Y, _ => ToYawPitchRoll(get()).Z };
            void Set(float deg)
            {
                var e = ToYawPitchRoll(get());
                if (a == 0) e.X = deg; else if (a == 1) e.Y = deg; else e.Z = deg;
                set(FromYawPitchRoll(e));
            }
            _pieceRows.Add(new PieceRow($"{prefix} {label}", () => $"{Get():0.0} deg",
                d => Set(Get() + d * (_coarse ? 15f : 2.5f)), v => Set(v)));
        }
    }

    private void CmRow(string name, Func<float> get, Action<float> set) =>
        _pieceRows.Add(new PieceRow(name, () => Cm(get()), d => set(get() + d * (_coarse ? 0.05f : 0.005f)), set)); // typed numbers arrive in metres (the table reads the cm unit)

    private void RebuildPieceRows()
    {
        _pieceRows.Clear();
        if (HasPiece)
        {
            ref ArmorPieceComponent P() => ref _piece.Get<ArmorPieceComponent>();
            _pieceRows.Add(new PieceRow("Name", () => P().Name, _ => { }, SetText: s => { P().Name = s.Trim(); return s.Trim().Length > 0; }));
            _pieceRows.Add(new PieceRow("Socket", () => P().Socket.Length > 0 ? P().Socket : "-", _ => { },
                SetText: s => { P().Socket = s.Trim() == "-" ? string.Empty : s.Trim(); return true; }));
            _pieceRows.Add(new PieceRow("Bone", () => P().Bone.Length > 0 ? P().Bone : "(root)", d =>
            {
                var bones = _boneLookup.Keys.OrderBy(b => b, StringComparer.Ordinal).ToList();
                if (bones.Count == 0) return;
                int i = bones.IndexOf(P().Bone);
                P().Bone = bones[((i < 0 ? 0 : i) + d + bones.Count) % bones.Count];
            }, SetText: s =>
            {
                s = s.Trim();
                if (s.Length > 0 && _boneLookup.Count > 0 && !_boneLookup.ContainsKey(s)) return false; // no rig in pieces mode: any name
                P().Bone = s;
                return true;
            }));
            // The piece's own fit on its bone, used only when no inventory socket places it.
            CmRow("Fit X (left)", () => P().Offset.X, v => P().Offset.X = v);
            CmRow("Fit Y (up)", () => P().Offset.Y, v => P().Offset.Y = v);
            CmRow("Fit Z (fwd)", () => P().Offset.Z, v => P().Offset.Z = v);
            AngleRows("Fit", () => P().Rotation, q => P().Rotation = q);

            if (CurrentPanel is { } panel)
            {
                _pieceRows.Add(new PieceRow("Panel name", () => panel.Name, _ => { }, SetText: s => { panel.Name = s.Trim(); return s.Trim().Length > 0; }));
                CmRow("Panel X", () => panel.Position.X, v => panel.Position.X = v);
                CmRow("Panel Y", () => panel.Position.Y, v => panel.Position.Y = v);
                CmRow("Panel Z", () => panel.Position.Z, v => panel.Position.Z = v);
                CmRow("Width", () => panel.Size.X, v => panel.Size.X = MathF.Max(0.01f, v));
                CmRow("Height", () => panel.Size.Y, v => panel.Size.Y = MathF.Max(0.01f, v));
                // Uniform scale of width and height; typed as a factor (1.2 = 20% bigger) or a percentage (120%).
                _pieceRows.Add(new PieceRow("Scale", () => "100 %", d => ScalePanel(MathF.Pow(_coarse ? 1.25f : 1.05f, d)),
                    SetText: t =>
                    {
                        t = t.Trim();
                        bool pct = t.EndsWith('%');
                        if (!float.TryParse(t.TrimEnd('%', ' '), NumberStyles.Float, CultureInfo.InvariantCulture, out float f) || !float.IsFinite(f)) return false;
                        if (pct || f > 10f) f /= 100f;
                        if (f <= 0.01f) return false;
                        ScalePanel(f);
                        return true;
                    }));
                AngleRows("Panel", () => panel.SafeRotation, q => panel.Rotation = q);
                _pieceRows.Add(new PieceRow("Order (outer >)", () => panel.Order.ToString(CultureInfo.InvariantCulture), d => panel.Order += d, v => panel.Order = (int)MathF.Round(v)));
                _pieceRows.Add(new PieceRow("Shade", () => $"{panel.Color.X:0.00}", d =>
                {
                    float s = Math.Clamp(panel.Color.X + d * 0.05f, 0.05f, 1f);
                    float k = panel.Color.X > 1e-3f ? s / panel.Color.X : 1f;
                    panel.Color = new Vector4(Math.Clamp(panel.Color.X * k, 0f, 1f), Math.Clamp(panel.Color.Y * k, 0f, 1f), Math.Clamp(panel.Color.Z * k, 0f, 1f), panel.Color.W);
                }));
            }
        }
        _pieceRow = Math.Clamp(_pieceRow, 0, Math.Max(0, _pieceRows.Count - 1));
        _uiDirty = true;
    }

    // =====================================================================================================
    // Test hit, overlay, panel
    // =====================================================================================================

    /// <summary>Puts the working piece's panels that the test ray crosses in front of the profile stack.</summary>
    private void PrependPanels(Vector3D<double> point, Vector3 forward)
    {
        if (!HasPiece || (!_pieceMode && Piece.Wearer == Entity.Null)) return;
        var from = point - (forward * _damage.PieceSearchDistance).ToDouble();
        _panelHits.Clear();
        _pieces.AddPanels(_piece, from, forward, _damage.PieceSearchDistance + _damage.PieceInsideDepth, _panelHits);
        _panelHits.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        for (int i = _panelHits.Count - 1; i >= 0; i--)
        {
            var h = _panelHits[i];
            float integrity = Piece.Integrity is { } ig && h.Panel < ig.Length ? ig[h.Panel] : 1f;
            _stack.Insert(0, new ArmorStackEntry(h.Definition, integrity, h.Normal));
        }
    }

    /// <summary>
    /// The piece frame's axes and every panel as a wireframe box (its rectangle at the outer face and inner face, as thick
    /// as its layers), the selected one thicker with its facing arrow and the gizmo.
    /// </summary>
    /// <summary>
    /// Shoots the selected round / weapon from the camera through the piece's panels at the clicked point (or the selected
    /// panel's centre): every panel the line crosses, outermost first, each with its own slope, as DamageSystem stacks them.
    /// </summary>
    public void TestPieceHit()
    {
        if (!HasPiece || !PieceFrame(out var origin, out var prot)) { SetStatus("Load a piece first."); return; }
        _view.Basis(out Vector3 forward, out _, out _);
        Vector3D<double> point;
        if (_testPoint is { } tp) point = tp;
        else if (CurrentPanel is { } panel) { ArmorPieceSystem.PanelWorld(panel, origin, prot, out point, out _); }
        else { SetStatus("Click a panel to test a hit."); return; }
        _stack.Clear();
        PrependPanels(point, forward);
        if (_stack.Count == 0) { _resultText = "The shot from the camera misses every panel there."; SetStatus(_resultText); return; }
        var zone = PieceZone(Piece.Socket);
        var result = _damage.Evaluate(TestInput().WithDirection(forward), _stack[0].Normal, _stack, zone);
        _testPoint = point;
        _resultText = $"{_weapons[_weaponIndex]} -> {_pieceId} ({zone})\n{string.Join(" + ", _stack.Select(x => x.Plate.Name))}\n{result.Outcome}: {result.BodyDamage:0.0} dmg, {result.Impulse:0.0} N*s\n" +
                      $"obliq {result.ObliquityDegrees:0} deg, {result.LayersPierced} layers pierced\nexit {result.ResidualVelocityMps:0} m/s, recoil {result.Recoil:0.00}";
        SetStatus($"Test: {result.Outcome}, {result.BodyDamage:0.0} damage through {_stack.Count} panel(s).");
    }

    /// <summary>Body zone a socket's piece protects (for the test hit's damage numbers).</summary>
    private static HitZone PieceZone(string socket)
    {
        string s = socket.ToLowerInvariant();
        if (s.Contains("head")) return HitZone.Head;
        if (s.Contains("neck")) return HitZone.Neck;
        if (s.Contains("waist") || s.Contains("hip") || s.Contains("pelvis")) return HitZone.Pelvis;
        if (s.Contains("chest") || s.Contains("torso") || s.Contains("back")) return HitZone.Chest;
        return HitZone.Other;
    }

    private void DrawPieceOverlay()
    {
        if (!_pieceMode || !HasPiece || !PieceFrame(out var pos, out var rot)) return;
        var pen = _view.Pen;
        var eye = CameraPosition;
        pen.Axes(pos, rot, 0.08f, 2f, 0.8f);
        var panels = Piece.Panels;
        for (int i = 0; i < panels.Count; i++)
        {
            var panel = panels[i];
            ArmorPieceSystem.PanelWorld(panel, pos, rot, out var c, out var pr);
            var color = i == _panel ? PanelColor : i == _hoverPanel ? HoverPanelColor : OtherPanelColor;
            float width = i == _panel ? 2.5f : 1.5f;
            Vector3 h = new(MathF.Abs(panel.Size.X) * 0.5f, MathF.Abs(panel.Size.Y) * 0.5f, MathF.Max(ArmorPieceSystem.MinVisualThickness, panel.ThicknessM) * 0.5f);
            Vector3D<double> Corner(int k) => c + Vector3.Transform(new Vector3((k & 1) != 0 ? h.X : -h.X, (k & 2) != 0 ? h.Y : -h.Y, (k & 4) != 0 ? h.Z : -h.Z), pr).ToDouble();
            for (int k = 0; k < 8; k++)
                for (int bit = 1; bit <= 4; bit <<= 1)
                    if ((k & bit) == 0) pen.Line(Corner(k), Corner(k | bit), color, width);
            // Diagonals of the outer face, so a panel reads as a plate (and its facing) from any side.
            pen.Line(Corner(4), Corner(7), color with { W = color.W * 0.45f }, 1f);
            pen.Line(Corner(5), Corner(6), color with { W = color.W * 0.45f }, 1f);
            if (i == _panel) pen.Arrow(c, c + (Vector3.Transform(Vector3.UnitZ, pr) * 0.08f).ToDouble(), color, 2f, 0.02f);
        }
        if (CurrentPanel is { } sel)
        {
            ArmorPieceSystem.PanelWorld(sel, pos, rot, out var gc, out var gr);
            Gizmo.Draw(pen, gc, Gizmo.Local ? gr : rot, eye);
        }
    }

    private void RefreshPieceUi()
    {
        SetText(_modeButton, _pieceMode ? "Edit: pieces" : "Edit: profile");
        SetText(_gizmoSpaceButton, Gizmo.Local ? "Axes: panel" : "Axes: piece");
        foreach (var w in _profileOnly)
            if (w.IsAlive() && w.Has<Asswipe.Shared.Components.UI.WidgetComponent>()) w.Get<Asswipe.Shared.Components.UI.WidgetComponent>().Visible = !_pieceMode;
        SetText(_pieceLabel, HasPiece
            ? $"{_pieceId}{(_pieceDirty ? " *" : "")}  {(_panel >= 0 ? $"{_panel + 1}/{Piece.Panels.Count} {CurrentPanel!.Name}" : $"-/{Piece.Panels.Count}")}"
            : "(no piece)");
        if (HasPiece)
        {
            ref var p = ref Piece;
            float mass = p.Panels.Sum(x => ArmorPieceAuthoring.PanelMassKg(x, _damage.Material));
            string panel = CurrentPanel is { } cp
                ? $"{string.Join(" / ", cp.Layers.Select(x => $"{x.Material.Id} {x.ThicknessMm:0.##}"))} = {cp.TotalThicknessMm:0.#} mm, {ArmorPieceAuthoring.PanelMassKg(cp, _damage.Material):0.00} kg"
                : "no panel selected";
            SetText(_pieceSummary, $"{panel}\npiece: {p.Panels.Count} panels, socket {(p.Socket.Length > 0 ? p.Socket : "-")}, ~{mass:0.0} kg");
        }
        else SetText(_pieceSummary, "Type an entity id and press Import / new.");
        _pieceTable?.Sync(_pieceTableWidget, _pieceRows, _pieceRow, _interaction.FocusedWidget);
    }
}
