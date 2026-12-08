using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using PieceRow = Asswipe.Client.Systems.UI.PropertyTable.Row;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Armor Editor, pieces mode: armor as entities. A piece is any entity prototype with an <see cref="ArmorPieceComponent"/>:
/// a fit on a bone (bone, offset, rotation) and flat panels (position, rotation, size in the piece's frame), each panel
/// an <see cref="ArmorPlateDefinition"/> with its own layers. The piece being edited is spawned and worn on the preview, so
/// edits show at once and "Test hit" goes through its panels before the profile's plates, the same way
/// <see cref="DamageSystem"/> resolves hits in game.
///
/// <para>"Import / new" takes the id typed in the field: an existing piece is loaded; any other entity prototype gets an
/// ArmorPiece component added to it (Save appends it to that entity's file); an unknown id starts a new piece that Save
/// writes to <c>Assets/Prototypes/Armor/Pieces/&lt;id&gt;.yml</c>.</para>
///
/// While the mode is on, the plate arrows and the layer / material / thickness controls edit the selected panel.
/// </summary>
public sealed partial class ArmorEditorSystem
{
    [Dependency] private ArmorPieceSystem _pieces = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    private static readonly Vector4 PanelColor = new(1.0f, 0.55f, 0.15f, 1.0f);
    private static readonly Vector4 OtherPanelColor = new(0.3f, 0.95f, 0.5f, 0.7f);

    private bool _pieceMode;
    private readonly List<string> _pieceIds = new();
    private int _pieceIndex = -1;
    private string _pieceId = string.Empty;
    private Entity _piece = Entity.Null;
    private int _panel = -1;
    private bool _pieceDirty;
    private PropertyTable? _pieceTable;
    private readonly List<PieceRow> _pieceRows = new();
    private int _pieceRow;
    private Entity _pieceLabel, _pieceInput, _pieceSummary, _pieceTableWidget, _modeButton, _wearButton;
    private bool _pieceWorn = true;
    private readonly List<ArmorPanelHit> _panelHits = new();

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
        _wearButton = Proto.FindWidget(root, "WearButton");
        (_pieceTable ??= new PropertyTable(Proto, "armp", visibleRows: 5, nameWidth: 110f, valueWidth: 112f)).Detach();
        RefreshPieceList(null);
        if (!HasPiece && _pieceIds.Count > 0) LoadPiece(_pieceIds[0]);
    }

    private void DetachPieces()
    {
        DropPiece();
        _pieceTable?.Detach();
        _pieceLabel = _pieceInput = _pieceSummary = _pieceTableWidget = _modeButton = _wearButton = Entity.Null;
        _pieceMode = false;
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

    /// <summary>Keeps the piece on the current preview (the preview is respawned when the entity prototype changes).</summary>
    private void UpdatePieces()
    {
        if (!HasPiece) return;
        ref var p = ref Piece;
        var preview = _view.Preview;
        if (_pieceWorn && SkeletonHierarchy.IsAlive(preview) && p.Wearer != preview) Rewear();
        if (!_pieceWorn && p.Wearer != Entity.Null) _pieces.Unequip(_piece);
    }

    /// <summary>Re-applies the authored fit and resets integrity to the panel count (after fit or panel-list edits).</summary>
    private void Rewear()
    {
        if (!HasPiece) return;
        ref var p = ref Piece;
        p.Integrity = null;
        if (_pieceWorn && SkeletonHierarchy.IsAlive(_view.Preview)) _pieces.Wear(_view.Preview, _piece);
        else p.Integrity = Enumerable.Repeat(1f, p.Panels.Count).ToArray();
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
        string how;
        if (isPiece)
        {
            // Spawn a throwaway copy just to read the authored component (prototype inheritance included), then edit a bare
            // entity: the piece's own mesh / physics stay out of the editor.
            var probe = Proto.SpawnFromPrototype(id);
            authored = SkeletonHierarchy.IsAlive(probe) && probe.Has<ArmorPieceComponent>()
                ? ArmorPieceAuthoring.Clone(probe.Get<ArmorPieceComponent>()) : new ArmorPieceComponent();
            if (SkeletonHierarchy.IsAlive(probe)) DespawnEntity(probe);
            how = $"Piece '{id}': {authored.Panels.Count} panels on '{authored.Bone}'.";
        }
        else
        {
            authored = new ArmorPieceComponent { Name = id, Bone = "chest", Socket = "Torso" };
            how = proto != null
                ? $"'{id}' is an entity without armor: it gets an ArmorPiece component. Add panels, then Save writes it into its file."
                : $"'{id}' is new: add panels, then Save writes Armor/Pieces/{id}.yml.";
        }
        if (string.IsNullOrEmpty(authored.Name)) authored.Name = id;

        _piece = SpawnEntity();
        AddComponent(_piece, new TransformComponent { Position = PreviewOrigin, Rotation = Quaternion.Identity, Scale = Vector3.One });
        AddComponent(_piece, authored);
        _pieceId = id;
        _panel = authored.Panels.Count > 0 ? 0 : -1;
        _layer = 0;
        _pieceDirty = !isPiece;
        Rewear();
        RefreshPieceList(isPiece ? null : id);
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
            case "arm:piece-wear":
                _pieceWorn = !_pieceWorn;
                Rewear();
                if (!_pieceWorn && HasPiece) _pieces.Unequip(_piece);
                SetStatus(_pieceWorn ? "The piece is worn on the preview." : "The piece is off (hidden from hits).");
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

    public void SetPieceMode(bool on)
    {
        _pieceMode = on;
        _layer = 0;
        RebuildProps();
        RebuildPieceRows();
        SetStatus(on ? "Editing armor pieces: the plate and layer controls now act on the selected panel."
                     : "Editing the armor profile (plates on colliders).");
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
                Rewear();
            }, SetText: s =>
            {
                s = s.Trim();
                if (s.Length > 0 && !_boneLookup.ContainsKey(s)) return false;
                P().Bone = s;
                Rewear();
                return true;
            }));
            CmRow("Fit X (left)", () => P().Offset.X, v => { P().Offset.X = v; Rewear(); });
            CmRow("Fit Y (up)", () => P().Offset.Y, v => { P().Offset.Y = v; Rewear(); });
            CmRow("Fit Z (fwd)", () => P().Offset.Z, v => { P().Offset.Z = v; Rewear(); });
            AngleRows("Fit", () => P().Rotation, q => { P().Rotation = q; Rewear(); });

            if (CurrentPanel is { } panel)
            {
                _pieceRows.Add(new PieceRow("Panel name", () => panel.Name, _ => { }, SetText: s => { panel.Name = s.Trim(); return s.Trim().Length > 0; }));
                CmRow("Panel X", () => panel.Position.X, v => panel.Position.X = v);
                CmRow("Panel Y", () => panel.Position.Y, v => panel.Position.Y = v);
                CmRow("Panel Z", () => panel.Position.Z, v => panel.Position.Z = v);
                CmRow("Width", () => panel.Size.X, v => panel.Size.X = MathF.Max(0.01f, v));
                CmRow("Height", () => panel.Size.Y, v => panel.Size.Y = MathF.Max(0.01f, v));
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
        if (!HasPiece || Piece.Wearer == Entity.Null) return;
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

    private void DrawPieceOverlay()
    {
        if (!_pieceMode || !HasPiece || !PieceFrame(out var pos, out var rot)) return;
        // Piece frame axes.
        _view.Line(_overlay, pos, pos + (Vector3.Transform(Vector3.UnitX, rot) * 0.06f).ToDouble(), new Vector4(1f, 0.3f, 0.3f, 1f), 3, 2f);
        _view.Line(_overlay, pos, pos + (Vector3.Transform(Vector3.UnitY, rot) * 0.06f).ToDouble(), new Vector4(0.3f, 1f, 0.3f, 1f), 3, 2f);
        _view.Line(_overlay, pos, pos + (Vector3.Transform(Vector3.UnitZ, rot) * 0.06f).ToDouble(), new Vector4(0.3f, 0.5f, 1f, 1f), 3, 2f);
        var panels = Piece.Panels;
        for (int i = 0; i < panels.Count; i++)
        {
            var panel = panels[i];
            ArmorPieceSystem.PanelWorld(panel, pos, rot, out var c, out var pr);
            Vector3 u = Vector3.Transform(Vector3.UnitX, pr) * (MathF.Abs(panel.Size.X) * 0.5f);
            Vector3 v = Vector3.Transform(Vector3.UnitY, pr) * (MathF.Abs(panel.Size.Y) * 0.5f);
            Vector3 n = Vector3.Transform(Vector3.UnitZ, pr);
            var color = i == _panel ? PanelColor : OtherPanelColor;
            float size = i == _panel ? 3f : 1.5f;
            var a = c + (-u - v).ToDouble(); var b = c + (u - v).ToDouble(); var d = c + (u + v).ToDouble(); var e = c + (-u + v).ToDouble();
            _view.Line(_overlay, a, b, color, 4, size);
            _view.Line(_overlay, b, d, color, 4, size);
            _view.Line(_overlay, d, e, color, 4, size);
            _view.Line(_overlay, e, a, color, 4, size);
            if (i == _panel) _view.Line(_overlay, c, c + (n * 0.1f).ToDouble(), color, 5, 3f);
        }
    }

    private void RefreshPieceUi()
    {
        SetText(_modeButton, _pieceMode ? "Edit: pieces" : "Edit: profile");
        SetText(_wearButton, _pieceWorn ? "Take off" : "Wear");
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
            SetText(_pieceSummary, $"{panel}\npiece: {p.Panels.Count} panels on {(p.Bone.Length > 0 ? p.Bone : "root")}, ~{mass:0.0} kg");
        }
        else SetText(_pieceSummary, "Type an entity id and press Import / new.");
        _pieceTable?.Sync(_pieceTableWidget, _pieceRows, _pieceRow, _interaction.FocusedWidget);
    }
}
