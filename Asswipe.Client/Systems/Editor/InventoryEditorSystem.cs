using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Inventory;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Inventory;
using Asswipe.Shared.YAML;
using Silk.NET.Input;
using Silk.NET.Maths;
using Row = Asswipe.Client.Systems.UI.PropertyTable.Row;
using Asswipe.Client.Graphics.Overlay;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Drives the "InventoryEditor" screen (Editor Selector > Inventory Editor): edits a kit (<see cref="InventoryPrototype"/>)
/// on its user entity, and that body's armor sockets.
///
/// <list type="bullet">
/// <item>Armor sockets belong to the body (<see cref="ArmorSocketsComponent"/> on the user entity's prototype): named
/// places on its skeleton, each a bone, a fit (offset and rotation in the bone's frame) and a scale. Pieces are authored
/// in their socket's frame at the reference size, so the socket's fit and scale seat every piece made for it on this
/// body. The gizmo moves and turns the selected socket, the table sets its scale; "Save sockets to body" (and Save, when
/// they changed) writes them into the user entity's file. A new socket for a piece starts at that piece's own fit.</item>
/// <item>Armor: which piece entity is worn at which socket ("Wear at socket" with a piece id).</item>
/// <item>Containers: when the selected armor is a container (has a Container component), its slots are listed: their
/// position / rotation in the piece's frame and what they accept are edited here and saved into the piece's own file,
/// and a weapon or entity id can be put in each slot.</item>
/// </list>
/// The preview wears the working inventory live through <see cref="InventorySystem"/> (the same path LoadKit
/// uses in game), with the container edits applied. Save writes <c>Assets/Prototypes/Inventories/&lt;id&gt;.yml</c>;
/// "Use on entity" sets <c>- type: LoadKit</c> on the user entity's prototype.
/// </summary>
public sealed class InventoryEditorSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private AnimationEvaluationSystem _evaluation = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private ArmorPieceSystem _pieces = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    public const string ScreenId = "InventoryEditor";
    public const string DefaultPrototype = "PlayerEntity";
    public static readonly Vector3D<double> PreviewOrigin = new(0.0, 5800.0, 0.0);

    private static readonly Vector4 SocketColor = new(0.35f, 0.75f, 1.0f, 0.9f);
    private static readonly Vector4 SlotColor = new(0.3f, 0.95f, 0.5f, 0.9f);
    private static readonly Vector4 SelectedColor = new(1.0f, 0.55f, 0.15f, 1.0f);
    private static readonly Vector4 HoverColor = new(1.0f, 0.3f, 0.25f, 1.0f);

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -59;

    private EditorViewport _view = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null;
    private Entity _status, _protoLabel, _invLabel, _socketLabel, _armorLabel, _containerLabel, _slotLabel, _itemsLabel,
        _invInput, _pieceInput, _itemInput, _stepButton, _socketTableWidget, _slotTableWidget;

    private readonly List<string> _protoIds = new();
    private int _protoIndex;
    private readonly List<string> _invIds = new();
    private int _invIndex;
    private InventoryPrototype _working = new();
    /// <summary>The body's armor sockets being edited (the user entity's ArmorSockets).</summary>
    private List<ArmorSocket> _sockets = new();
    private bool _socketsDirty;
    private readonly Dictionary<string, ContainerComponent> _containers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _containerDirty = new(StringComparer.Ordinal);
    private int _socket = -1, _armor = -1, _slot = -1;
    private bool _dirty, _coarse, _rigReady, _applyPending, _uiDirty = true;
    private string _statusText = string.Empty;
    private readonly Dictionary<string, Entity> _boneLookup = new(StringComparer.Ordinal);
    private (int Socket, int Slot) _hover = (-1, -1);
    private Entity _gizmoSpaceButton;

    /// <summary>Moves, turns and scales the selected socket on the body.</summary>
    public TransformGizmo Gizmo { get; } = new() { ShowScale = true, ScaleSnap = 0.025f };

    private PropertyTable? _socketTable, _slotTable;
    private readonly List<Row> _socketRows = new(), _slotRows = new();
    private int _socketRow, _slotRow;
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();

    public InventoryPrototype Working => _working;
    public List<ArmorSocket> Sockets => _sockets;
    public bool SocketsDirty => _socketsDirty;
    public Vector3D<double> CameraPosition => SkeletonHierarchy.IsAlive(_view.Camera) ? _view.Camera.Get<TransformComponent>().Position : PreviewOrigin;
    public Entity PreviewEntity => _view?.Preview ?? Entity.Null;
    public bool RigReady => _rigReady;
    public bool Dirty => _dirty;
    public string StatusText => _statusText;
    public int SelectedSocket => _socket;
    public int SelectedArmor => _armor;
    public int SelectedSlot => _slot;
    public PropertyTable? SocketTable => _socketTable;
    public PropertyTable? SlotTable => _slotTable;
    public IReadOnlyList<Row> SocketRows => _socketRows;
    public IReadOnlyList<Row> SlotRows => _slotRows;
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

        if (SkeletonHierarchy.IsAlive(_view.Preview) && !_rigReady) TryInitializeRig();
        if (_rigReady && _applyPending) ApplyPreview();

        _view.UpdateCamera(blockMouse: Gizmo.Dragging);
        if (_rigReady) UpdateHover();
        DrawOverlay();
        if (_uiDirty) RefreshUi();
    }

    // =====================================================================================================
    // Attach / load
    // =====================================================================================================

    private void Attach(Entity root)
    {
        _root = root;
        Entity W(string name) => Proto.FindWidget(root, name);
        _overlay = W("Overlay"); _status = W("StatusLabel"); _protoLabel = W("ProtoLabel"); _invLabel = W("InvLabel");
        _socketLabel = W("SocketLabel"); _armorLabel = W("ArmorLabel"); _containerLabel = W("ContainerLabel"); _slotLabel = W("SlotLabel");
        _itemsLabel = W("ItemsLabel"); _invInput = W("InvIdInput"); _pieceInput = W("PieceIdInput"); _itemInput = W("ItemIdInput");
        _stepButton = W("StepButton"); _socketTableWidget = W("SocketTable"); _slotTableWidget = W("SlotTable");
        _gizmoSpaceButton = W("GizmoSpaceButton");
        (_socketTable ??= new PropertyTable(Proto, "invp", visibleRows: 8, nameWidth: 110f, valueWidth: 112f)).Detach();
        (_slotTable ??= new PropertyTable(Proto, "invs", visibleRows: 8, nameWidth: 110f, valueWidth: 112f)).Detach();

        _protoIds.Clear();
        _protoIds.AddRange(_view.MeshPrototypeIds().Where(id =>
            Proto.TryGetEntityPrototype(id) is { } p && !p.Components.Keys.Any(k => string.Equals(k, ArmorPieceAuthoring.ComponentName, StringComparison.OrdinalIgnoreCase))
            && _view.PrototypeRagdollProfile(id) != null));
        _view.PlaceStage(PreviewOrigin);
        _view.EnsureCamera();
        RefreshInventoryList(null);

        string initial = _protoIds.Contains(DefaultPrototype) ? DefaultPrototype : _protoIds.FirstOrDefault() ?? string.Empty;
        if (initial.Length > 0) LoadPrototype(initial);
        else SetStatus("No character prototype (mesh + ragdoll) to dress.");
        _uiDirty = true;
    }

    private void Detach()
    {
        if (SkeletonHierarchy.IsAlive(_view.Preview)) _inventory.Clear(_view.Preview);
        _view.Close();
        _socketTable?.Detach();
        _slotTable?.Detach();
        _root = _overlay = _status = _protoLabel = _invLabel = _socketLabel = _armorLabel = _containerLabel = _slotLabel = _itemsLabel =
            _invInput = _pieceInput = _itemInput = _stepButton = _socketTableWidget = _slotTableWidget = _gizmoSpaceButton = Entity.Null;
        _rigReady = false;
    }

    private void RefreshInventoryList(string? include)
    {
        _invIds.Clear();
        _invIds.AddRange(Proto.EnumeratePrototypes<InventoryPrototype>().Select(p => p.ID));
        if (include != null && !_invIds.Contains(include)) _invIds.Add(include);
        _invIds.Sort(StringComparer.OrdinalIgnoreCase);
    }

    public void LoadPrototype(string id)
    {
        if (SkeletonHierarchy.IsAlive(_view.Preview)) _inventory.Clear(_view.Preview);
        if (!_view.LoadPreview(id, out string error)) { SetStatus(error); return; }
        // The preview wears the working copy, not whatever its prototype loads.
        if (_view.Preview.Has<LoadKitComponent>()) _view.Preview.Remove<LoadKitComponent>();
        // The body's sockets: edited here, saved back into this prototype's file.
        _sockets = InventoryAuthoring.Clone(_view.Preview.Has<ArmorSocketsComponent>() ? _view.Preview.Get<ArmorSocketsComponent>().Sockets : null);
        _socketsDirty = false;
        _socket = _sockets.Count > 0 ? 0 : -1;
        _protoIndex = Math.Max(0, _protoIds.IndexOf(id));
        _rigReady = false;
        _boneLookup.Clear();

        string? loads = _view.PrototypeComponentField(id, InventoryAuthoring.LoadComponentName, "inventory");
        string inv = loads
            ?? Proto.EnumeratePrototypes<InventoryPrototype>().FirstOrDefault(p => p.User.Id == id)?.ID
            ?? id + "Kit";
        RefreshInventoryList(inv);
        LoadInventory(inv);
        SetStatus($"Loading '{id}'...");
    }

    public void LoadInventory(string id)
    {
        var saved = Proto.TryIndex<InventoryPrototype>(id);
        _working = saved != null ? InventoryAuthoring.Clone(saved) : new InventoryPrototype { ID = id, User = _view.PreviewPrototype };
        _invIndex = Math.Max(0, _invIds.IndexOf(id));
        _containers.Clear();
        _containerDirty.Clear();
        _dirty = false;
        _armor = _working.Armor.Count > 0 ? 0 : -1;
        _slot = -1;
        SetText(_invInput, id);
        SyncSelection(fromArmor: true);
        _applyPending = true;
        SetStatus(saved != null ? $"Inventory '{id}': {_working.Armor.Count} armor pieces, {_working.Items.Count} items." : $"'{id}' is new: add sockets and armor.");
    }

    private void TryInitializeRig()
    {
        if (_evaluation.GetRestPose(_view.Preview) == null) return;
        SkeletonHierarchy.BuildBoneNameMap(_view.Preview, _boneLookup);
        _rigReady = true;
        _applyPending = true;
        RebuildRows();
        SetStatus($"{_view.PreviewPrototype} wearing '{_working.ID}'.");
    }

    // =====================================================================================================
    // Working container slots (per piece id)
    // =====================================================================================================

    /// <summary>The working (possibly unsaved) container of piece <paramref name="pieceId"/>, or null when it has none.</summary>
    private ContainerComponent? WorkingContainer(string pieceId)
    {
        if (_containers.TryGetValue(pieceId, out var c)) return c;
        var proto = Proto.TryGetEntityPrototype(pieceId);
        if (proto == null || !proto.Components.Keys.Any(k => string.Equals(k, InventoryAuthoring.ContainerComponentName, StringComparison.OrdinalIgnoreCase))) return null;
        var probe = Proto.SpawnFromPrototype(pieceId);
        ContainerComponent? found = SkeletonHierarchy.IsAlive(probe) && probe.Has<ContainerComponent>() ? InventoryAuthoring.Clone(probe.Get<ContainerComponent>()) : null;
        if (SkeletonHierarchy.IsAlive(probe)) DespawnEntity(probe);
        if (found is { } f) _containers[pieceId] = f;
        return found;
    }

    private InventoryArmorEntry? CurrentArmor => _armor >= 0 && _armor < _working.Armor.Count ? _working.Armor[_armor] : null;
    private ArmorSocket? CurrentSocket => _socket >= 0 && _socket < _sockets.Count ? _sockets[_socket] : null;
    private ContainerComponent? CurrentContainer => CurrentArmor is { } a ? WorkingContainer(a.Item) : null;
    private ContainerSlot? CurrentSlot => CurrentContainer is { } c && _slot >= 0 && _slot < c.Slots.Count ? c.Slots[_slot] : null;

    private InventoryItemEntry? ItemIn(string socket, string slot) =>
        _working.Items.FirstOrDefault(i => i.Container == socket && i.Slot == slot);

    /// <summary>Keeps socket / slot selection consistent with the selected armor (or the armor with the selected socket).</summary>
    private void SyncSelection(bool fromArmor)
    {
        if (fromArmor && CurrentArmor is { } a)
        {
            int s = _sockets.FindIndex(x => x.Name == a.Socket);
            if (s >= 0) _socket = s;
        }
        else if (!fromArmor && CurrentSocket is { } sock)
        {
            int ai = _working.Armor.FindIndex(x => x.Socket == sock.Name);
            if (ai >= 0) _armor = ai;
        }
        var c = CurrentContainer;
        int n = c?.Slots.Count ?? 0;
        _slot = n == 0 ? -1 : Math.Clamp(_slot, 0, n - 1);
        RebuildRows();
    }

    // =====================================================================================================
    // Actions
    // =====================================================================================================

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (IsMine(ev.Action)) _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (IsMine(ev.Action)) _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    private static bool IsMine(string action) =>
        action.StartsWith("inv:", StringComparison.Ordinal) || action.StartsWith("invp:", StringComparison.Ordinal) || action.StartsWith("invs:", StringComparison.Ordinal);

    private static int Dir(string action) => action.EndsWith("next") ? 1 : -1;

    /// <summary>Runs an editor action by name (buttons, console and tests use the same path).</summary>
    public void Handle(string action, Entity widget = default, string text = "")
    {
        _uiDirty = true;
        if (_socketTable != null && _socketTable.TryHandle(action, widget, text, _socketRows, out int row, out bool changed))
        {
            string name = _socketRows[row].Name;
            _socketRow = row;
            if (changed)
            {
                if (name == "Armor socket") _dirty = true; else _socketsDirty = true; // the rest of the table is the body's socket
                _applyPending = true;
                RebuildRows();
                _socketRow = Math.Max(0, _socketRows.FindIndex(r => r.Name == name));
            }
            return;
        }
        if (_slotTable != null && _slotTable.TryHandle(action, widget, text, _slotRows, out row, out changed))
        {
            string name = _slotRows[row].Name;
            _slotRow = row;
            if (changed && CurrentArmor is { } ca)
            {
                _containerDirty.Add(ca.Item);
                _applyPending = true;
                RebuildRows();
                _slotRow = Math.Max(0, _slotRows.FindIndex(r => r.Name == name));
            }
            return;
        }

        switch (action)
        {
            case "inv:proto-prev":
            case "inv:proto-next":
                if (_protoIds.Count == 0) break;
                _protoIndex = (_protoIndex + Dir(action) + _protoIds.Count) % _protoIds.Count;
                LoadPrototype(_protoIds[_protoIndex]);
                break;
            case "inv:inv-prev":
            case "inv:inv-next":
                if (_invIds.Count == 0) break;
                _invIndex = (_invIndex + Dir(action) + _invIds.Count) % _invIds.Count;
                LoadInventory(_invIds[_invIndex]);
                break;
            case "inv:revert":
                LoadInventory(_working.ID);
                break;
            case "inv:step":
                _coarse = !_coarse;
                break;

            case "inv:socket-prev":
            case "inv:socket-next":
                if (_sockets.Count == 0) break;
                _socket = ((_socket < 0 ? 0 : _socket) + Dir(action) + _sockets.Count) % _sockets.Count;
                SyncSelection(fromArmor: false);
                break;
            case "inv:socket-add":
                AddSocket(null, null);
                break;
            case "inv:socket-remove":
                RemoveSocket();
                break;
            case "inv:sockets-save":
                SaveSockets();
                break;
            case "inv:gizmo-space":
                Gizmo.Local = !Gizmo.Local;
                break;

            case "inv:armor-prev":
            case "inv:armor-next":
                if (_working.Armor.Count == 0) break;
                _armor = ((_armor < 0 ? 0 : _armor) + Dir(action) + _working.Armor.Count) % _working.Armor.Count;
                _slot = 0;
                SyncSelection(fromArmor: true);
                break;
            case "inv:armor-add":
                AddArmor((text.Length > 0 ? text : GetText(_pieceInput)).Trim());
                break;
            case "inv:armor-remove":
                RemoveArmor();
                break;

            case "inv:slot-prev":
            case "inv:slot-next":
                if (CurrentContainer is not { Slots.Count: > 0 } sc) break;
                _slot = ((_slot < 0 ? 0 : _slot) + Dir(action) + sc.Slots.Count) % sc.Slots.Count;
                RebuildRows();
                break;
            case "inv:slot-add":
                AddSlot();
                break;
            case "inv:slot-remove":
                RemoveSlot();
                break;
            case "inv:container-save":
                SaveContainer();
                break;

            case "inv:item-set":
                SetItem((text.Length > 0 ? text : GetText(_itemInput)).Trim());
                break;
            case "inv:item-clear":
                SetItem(string.Empty);
                break;

            case "inv:save":
                Save((text.Length > 0 ? text : GetText(_invInput)).Trim());
                break;
            case "inv:use":
                UseOnEntity();
                break;
        }
    }

    // ---- sockets --------------------------------------------------------------------------------------------

    private string UniqueSocketName(string wanted)
    {
        string name = wanted.Length > 0 ? wanted : "Socket";
        for (int n = 2; _sockets.Any(s => s.Name == name); n++) name = $"{wanted} {n}";
        return name;
    }

    /// <summary>Adds a socket: at <paramref name="fit"/> (a piece's own fit) when given, else on the selected socket's bone.</summary>
    private ArmorSocket AddSocket(string? name, ArmorPieceComponent? fit)
    {
        var s = new ArmorSocket { Name = UniqueSocketName(name ?? $"Socket {_sockets.Count + 1}") };
        if (fit is { } f)
        {
            s.Bone = f.Bone.Length > 0 ? f.Bone : "chest";
            s.Offset = f.Offset;
            s.Rotation = f.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(f.Rotation) : Quaternion.Identity;
        }
        else if (CurrentSocket is { } cur) s.Bone = cur.Bone;
        _sockets.Add(s);
        _socket = _sockets.Count - 1;
        _socketsDirty = true;
        SyncSelection(fromArmor: false);
        SetStatus($"Added socket '{s.Name}' on '{s.Bone}'.");
        return s;
    }

    private void RemoveSocket()
    {
        if (CurrentSocket is not { } s) return;
        _sockets.RemoveAt(_socket);
        int removed = _working.Armor.RemoveAll(a => a.Socket == s.Name);
        _working.Items.RemoveAll(i => i.Container == s.Name);
        _socket = Math.Min(_socket, _sockets.Count - 1);
        _armor = Math.Min(_armor, _working.Armor.Count - 1);
        _socketsDirty = true;
        if (removed > 0) _dirty = true;
        _applyPending = true;
        SyncSelection(fromArmor: true);
        SetStatus($"Removed socket '{s.Name}'{(removed > 0 ? $" and the armor worn there" : "")}.");
    }

    // ---- armor ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Wears piece <paramref name="pieceId"/>: at the selected socket when it is free, else at the socket named like the
    /// piece's own socket, else at a new socket made from the piece's own fit.
    /// </summary>
    public void AddArmor(string pieceId)
    {
        var proto = Proto.TryGetEntityPrototype(pieceId);
        if (proto == null || !proto.Components.Keys.Any(k => string.Equals(k, ArmorPieceAuthoring.ComponentName, StringComparison.OrdinalIgnoreCase)))
        {
            SetStatus($"'{pieceId}' is not an armor piece (make it one in Armor Editor > pieces).");
            return;
        }
        var probe = Proto.SpawnFromPrototype(pieceId);
        ArmorPieceComponent fit = SkeletonHierarchy.IsAlive(probe) && probe.Has<ArmorPieceComponent>() ? ArmorPieceAuthoring.Clone(probe.Get<ArmorPieceComponent>()) : new ArmorPieceComponent();
        if (SkeletonHierarchy.IsAlive(probe)) DespawnEntity(probe);

        ArmorSocket? socket = null;
        if (CurrentSocket is { } cur && !_working.Armor.Any(a => a.Socket == cur.Name)) socket = cur;
        string wanted = fit.Socket.Length > 0 ? fit.Socket : pieceId;
        socket ??= _sockets.FirstOrDefault(s => s.Name == wanted && !_working.Armor.Any(a => a.Socket == s.Name));
        socket ??= AddSocket(wanted, fit);

        _working.Armor.Add(new InventoryArmorEntry { Socket = socket.Name, Item = pieceId });
        _armor = _working.Armor.Count - 1;
        _slot = 0;
        _dirty = true;
        _applyPending = true;
        SyncSelection(fromArmor: true);
        SetStatus($"'{pieceId}' is worn at socket '{socket.Name}' ({socket.Bone}){(WorkingContainer(pieceId) != null ? ": it is a container, fill its slots on the right" : "")}.");
    }

    private void RemoveArmor()
    {
        if (CurrentArmor is not { } a) return;
        _working.Armor.RemoveAt(_armor);
        _working.Items.RemoveAll(i => i.Container == a.Socket && !_working.Armor.Any(x => x.Socket == a.Socket));
        _armor = Math.Min(_armor, _working.Armor.Count - 1);
        _dirty = true;
        _applyPending = true;
        // Keep the freed socket selected (so "- Socket" removes it next, or another piece can be worn there).
        int freed = _sockets.FindIndex(s => s.Name == a.Socket);
        if (freed >= 0) _socket = freed;
        SyncSelection(fromArmor: false);
        SetStatus($"Took off '{a.Item}'.");
    }

    // ---- container slots ------------------------------------------------------------------------------------

    private void AddSlot()
    {
        if (CurrentArmor is not { } a) { SetStatus("Select a worn piece first."); return; }
        var c = WorkingContainer(a.Item) ?? new ContainerComponent();
        var from = CurrentSlot;
        var s = from != null ? InventoryAuthoring.Clone(from) : new ContainerSlot { Position = new Vector3(0f, 0f, 0.15f) };
        s.Name = $"Slot {c.Slots.Count + 1}";
        if (from != null) s.Position += new Vector3(0.05f, 0f, 0f);
        c.Slots.Add(s);
        _containers[a.Item] = c;
        _containerDirty.Add(a.Item);
        _slot = c.Slots.Count - 1;
        _applyPending = true;
        RebuildRows();
        SetStatus($"Added slot '{s.Name}' to '{a.Item}' (Save slots writes it to the piece).");
    }

    private void RemoveSlot()
    {
        if (CurrentArmor is not { } a || CurrentContainer is not { } c || CurrentSlot is not { } s) return;
        c.Slots.RemoveAt(_slot);
        _working.Items.RemoveAll(i => i.Container == a.Socket && i.Slot == s.Name);
        _containerDirty.Add(a.Item);
        _slot = Math.Min(_slot, c.Slots.Count - 1);
        _dirty = true;
        _applyPending = true;
        RebuildRows();
        SetStatus($"Removed slot '{s.Name}'.");
    }

    public void SaveContainer()
    {
        if (CurrentArmor is not { } a || CurrentContainer is not { } c) { SetStatus("The selected armor has no container slots."); return; }
        try
        {
            string path = InventoryAuthoring.SaveContainer(a.Item, c, out _);
            Proto.RegisterEntityText(File.ReadAllText(path));
            _containerDirty.Remove(a.Item);
            SetStatus($"Saved {c.Slots.Count} slots of '{a.Item}' to {path}");
        }
        catch (Exception ex)
        {
            LogError($"Saving the container of '{a.Item}' failed: {ex.Message}");
            SetStatus($"Save failed: {ex.Message}");
        }
    }

    public void SetItem(string itemId)
    {
        if (CurrentArmor is not { } a || CurrentSlot is not { } s) { SetStatus("Select a container slot first."); return; }
        var existing = ItemIn(a.Socket, s.Name);
        if (itemId.Length == 0)
        {
            if (existing != null) _working.Items.Remove(existing);
            SetStatus($"Emptied '{s.Name}'.");
        }
        else
        {
            var weapon = Proto.TryIndex<CombatWeaponPrototype>(itemId);
            if (weapon == null && Proto.TryGetEntityPrototype(itemId) == null) { SetStatus($"'{itemId}' is neither a weapon nor an entity."); return; }
            if (existing != null) existing.Item = itemId;
            else _working.Items.Add(new InventoryItemEntry { Container = a.Socket, Slot = s.Name, Item = itemId });
            bool tool = Proto.TryGetEntityPrototype(itemId)?.Components is { } parts && (parts.ContainsKey("Tool") || parts.ContainsKey("BoardTool"));
            SetStatus(s.Takes(itemId, weapon, tool) ? $"'{itemId}' goes in '{s.Name}'." : $"'{itemId}' put in '{s.Name}', but the slot accepts [{string.Join(", ", s.Accepts)}].");
        }
        _dirty = true;
        _applyPending = true;
    }

    // ---- save -----------------------------------------------------------------------------------------------

    private void Save(string id)
    {
        if (!PrototypeFileWriter.IsValidId(id)) { SetStatus("Inventory ids may use letters, digits, '_', '-' and '.'."); return; }
        _working.ID = id;
        if (!_working.User.IsValid) _working.User = _view.PreviewPrototype;
        try
        {
            string path = InventoryAuthoring.Save(_working);
            Proto.RegisterDataPrototype(InventoryAuthoring.Clone(_working));
            RefreshInventoryList(id);
            _invIndex = Math.Max(0, _invIds.IndexOf(id));
            _dirty = false;
            SetText(_invInput, id);
            string sockets = _socketsDirty && SaveSocketsCore(out string sp) ? $" Sockets saved to {Path.GetFileName(sp)}." : string.Empty;
            string unsaved = _containerDirty.Count > 0 ? $" Container slots of {string.Join(", ", _containerDirty)} are not saved yet (Save slots)." : string.Empty;
            SetStatus($"Saved '{id}' to {path}.{sockets}{unsaved}");
        }
        catch (Exception ex)
        {
            LogError($"Saving inventory '{id}' failed: {ex.Message}");
            SetStatus($"Save failed: {ex.Message}");
        }
    }

    /// <summary>Writes the body's armor sockets (fit and scale) into the user entity's prototype file.</summary>
    public void SaveSockets()
    {
        if (SaveSocketsCore(out string path)) SetStatus($"Saved {_sockets.Count} armor sockets of '{_view.PreviewPrototype}' to {path}");
    }

    private bool SaveSocketsCore(out string path)
    {
        path = string.Empty;
        string entity = _view.PreviewPrototype;
        if (entity.Length == 0) return false;
        try
        {
            path = InventoryAuthoring.SaveSockets(entity, _sockets, out _);
            Proto.RegisterEntityText(File.ReadAllText(path));
            _socketsDirty = false;
            return true;
        }
        catch (Exception ex)
        {
            LogError($"Saving the armor sockets of '{entity}' failed: {ex.Message}");
            SetStatus($"Saving sockets failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Sets <c>- type: LoadKit</c> (this inventory) on the user entity's prototype.</summary>
    private void UseOnEntity()
    {
        string entity = _view.PreviewPrototype;
        if (entity.Length == 0) return;
        if (Proto.TryIndex<InventoryPrototype>(_working.ID) == null) { SetStatus("Save the inventory first."); return; }
        try
        {
            string path = InventoryAuthoring.SetLoadKit(entity, _working.ID, out _);
            Proto.RegisterEntityText(File.ReadAllText(path));
            SetStatus($"'{entity}' now loads '{_working.ID}' ({Path.GetFileName(path)}).");
        }
        catch (Exception ex)
        {
            LogError($"Setting LoadKit on '{entity}' failed: {ex.Message}");
            SetStatus($"Failed: {ex.Message}");
        }
    }

    /// <summary>Re-dresses the preview from the working copy (with unsaved container slots).</summary>
    private void ApplyPreview()
    {
        _applyPending = false;
        if (!SkeletonHierarchy.IsAlive(_view.Preview)) return;
        var applied = _inventory.Apply(_view.Preview, _working, WorkingContainer, _sockets);
        if (applied.Problems.Count > 0) SetStatus(string.Join("; ", applied.Problems));
        _uiDirty = true;
    }

    // =====================================================================================================
    // Rows
    // =====================================================================================================

    private static string Cm(float m) => (m * 100f).ToString("0.0", CultureInfo.InvariantCulture) + " cm";

    private void CmRow(List<Row> rows, string name, Func<float> get, Action<float> set) =>
        rows.Add(new Row(name, () => Cm(get()), d => set(get() + d * (_coarse ? 0.05f : 0.005f)), set));

    /// <summary>
    /// A scale row shown in percent: steps by 2.5% (coarse 10%), typed as a percentage ("110", "110%") or a factor
    /// ("1.1"). A NaN value shows "mixed" (the uniform row of a non-uniform scale); <paramref name="stepFrom"/> is what it
    /// steps from then.
    /// </summary>
    private void ScaleRow(List<Row> rows, string name, Func<float> get, Action<float> set, Func<float>? stepFrom = null) =>
        rows.Add(new Row(name, () => float.IsNaN(get()) ? "mixed" : $"{get() * 100f:0.#} %",
            d => set(Math.Clamp((stepFrom ?? get)() + d * (_coarse ? 0.1f : 0.025f), 0.05f, 10f)),
            SetText: t =>
            {
                t = t.Trim();
                bool pct = t.EndsWith('%');
                if (!float.TryParse(t.TrimEnd('%', ' '), NumberStyles.Float, CultureInfo.InvariantCulture, out float f) || !float.IsFinite(f)) return false;
                if (pct || f > 10f) f /= 100f;
                if (f < 0.05f || f > 10f) return false;
                set(f);
                return true;
            }));

    private void AngleRows(List<Row> rows, string prefix, Func<Quaternion> get, Action<Quaternion> set)
    {
        for (int axis = 0; axis < 3; axis++)
        {
            int a = axis;
            string label = a switch { 0 => "yaw (Y)", 1 => "pitch (X)", _ => "roll (Z)" };
            float Get() { var e = ArmorEditorSystem.ToYawPitchRoll(get()); return a == 0 ? e.X : a == 1 ? e.Y : e.Z; }
            void Set(float deg)
            {
                var e = ArmorEditorSystem.ToYawPitchRoll(get());
                if (a == 0) e.X = deg; else if (a == 1) e.Y = deg; else e.Z = deg;
                const float k = MathF.PI / 180f;
                set(Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(e.X * k, e.Y * k, e.Z * k)));
            }
            rows.Add(new Row($"{prefix} {label}", () => $"{Get():0.0} deg", d => Set(Get() + d * (_coarse ? 15f : 2.5f)), Set));
        }
    }

    private void RebuildRows()
    {
        _socketRows.Clear();
        if (CurrentSocket is { } s)
        {
            _socketRows.Add(new Row("Socket name", () => s.Name, _ => { }, SetText: t =>
            {
                t = t.Trim();
                if (t.Length == 0 || _sockets.Any(x => x != s && x.Name == t)) return false;
                foreach (var a in _working.Armor.Where(a => a.Socket == s.Name)) a.Socket = t;
                foreach (var i in _working.Items.Where(i => i.Container == s.Name)) i.Container = t;
                s.Name = t;
                return true;
            }));
            _socketRows.Add(new Row("Bone", () => s.Bone, d =>
            {
                var bones = _boneLookup.Keys.OrderBy(b => b, StringComparer.Ordinal).ToList();
                if (bones.Count == 0) return;
                int i = bones.IndexOf(s.Bone);
                s.Bone = bones[((i < 0 ? 0 : i) + d + bones.Count) % bones.Count];
            }, SetText: t => { t = t.Trim(); if (!_boneLookup.ContainsKey(t)) return false; s.Bone = t; return true; }));
            CmRow(_socketRows, "Offset X", () => s.Offset.X, v => s.Offset.X = v);
            CmRow(_socketRows, "Offset Y", () => s.Offset.Y, v => s.Offset.Y = v);
            CmRow(_socketRows, "Offset Z", () => s.Offset.Z, v => s.Offset.Z = v);
            AngleRows(_socketRows, "Fit", () => s.Rotation, q => s.Rotation = q);
            // Scale of the body at this socket relative to the reference pieces are authored at.
            ScaleRow(_socketRows, "Scale", () => { var v = s.SafeScale; return MathF.Abs(v.X - v.Y) < 1e-4f && MathF.Abs(v.X - v.Z) < 1e-4f ? v.X : float.NaN; },
                v => s.Scale = new Vector3(v), () => s.SafeScale.X);
            ScaleRow(_socketRows, "Scale X", () => s.SafeScale.X, v => s.Scale = s.SafeScale with { X = v });
            ScaleRow(_socketRows, "Scale Y", () => s.SafeScale.Y, v => s.Scale = s.SafeScale with { Y = v });
            ScaleRow(_socketRows, "Scale Z", () => s.SafeScale.Z, v => s.Scale = s.SafeScale with { Z = v });
        }
        if (CurrentArmor is { } armor)
        {
            _socketRows.Add(new Row("Armor socket", () => armor.Socket, d =>
            {
                if (_sockets.Count == 0) return;
                int i = _sockets.FindIndex(x => x.Name == armor.Socket);
                string old = armor.Socket;
                armor.Socket = _sockets[((i < 0 ? 0 : i) + d + _sockets.Count) % _sockets.Count].Name;
                foreach (var it in _working.Items.Where(it => it.Container == old)) it.Container = armor.Socket;
            }));
        }
        _socketRow = Math.Clamp(_socketRow, 0, Math.Max(0, _socketRows.Count - 1));

        _slotRows.Clear();
        if (CurrentSlot is { } slot && CurrentArmor is { } owner)
        {
            _slotRows.Add(new Row("Slot name", () => slot.Name, _ => { }, SetText: t =>
            {
                t = t.Trim();
                if (t.Length == 0) return false;
                foreach (var i in _working.Items.Where(i => i.Container == owner.Socket && i.Slot == slot.Name)) i.Slot = t;
                slot.Name = t;
                return true;
            }));
            CmRow(_slotRows, "Slot X", () => slot.Position.X, v => slot.Position.X = v);
            CmRow(_slotRows, "Slot Y", () => slot.Position.Y, v => slot.Position.Y = v);
            CmRow(_slotRows, "Slot Z", () => slot.Position.Z, v => slot.Position.Z = v);
            AngleRows(_slotRows, "Slot", () => slot.SafeRotation, q => slot.Rotation = q);
            _slotRows.Add(new Row("Accepts", () => slot.Accepts.Count == 0 ? "anything" : string.Join(",", slot.Accepts), d =>
            {
                // Step through common filters; type a comma list for anything else.
                string[] presets = { "", "Item", "Blade", "Firearm", "Throwable", "Blade,Throwable", "Bow", "Blunt" };
                string cur = string.Join(",", slot.Accepts);
                int i = Array.IndexOf(presets, cur);
                string next = presets[((i < 0 ? 0 : i) + d + presets.Length) % presets.Length];
                slot.Accepts = next.Length == 0 ? new List<string>() : next.Split(',').ToList();
            }, SetText: t =>
            {
                t = t.Trim();
                slot.Accepts = t.Length == 0 || t == "anything" ? new List<string>()
                    : t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                return true;
            }));
            _slotRows.Add(new Row("One-handed only", () => slot.OneHandedOnly ? "yes" : "no", _ => slot.OneHandedOnly = !slot.OneHandedOnly));
            _slotRows.Add(new Row("Draw hand", () => slot.Hand, _ => slot.Hand = slot.Hand == "hand.R" ? "hand.L" : "hand.R"));
        }
        _slotRow = Math.Clamp(_slotRow, 0, Math.Max(0, _slotRows.Count - 1));
        _uiDirty = true;
    }

    /// <summary>Scrolls a table to the named row and selects it (tests / console).</summary>
    public bool RevealRow(bool slotTable, string name)
    {
        var rows = slotTable ? _slotRows : _socketRows;
        var table = slotTable ? _slotTable : _socketTable;
        int i = rows.FindIndex(r => r.Name == name);
        if (i < 0 || table == null) return false;
        if (slotTable) _slotRow = i; else _socketRow = i;
        table.Reveal(i);
        _uiDirty = true;
        return true;
    }

    public void SelectArmor(int index) { _armor = index; _slot = 0; SyncSelection(fromArmor: true); _uiDirty = true; }
    public void SelectSlot(int index) { _slot = index; RebuildRows(); }

    // =====================================================================================================
    // Viewport
    // =====================================================================================================

    private bool TrySocketWorld(ArmorSocket s, out Vector3D<double> position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        if (!_boneLookup.TryGetValue(s.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone)) return false;
        var m = SkeletonHierarchy.ComputeWorldMatrix(bone);
        var br = Asswipe.Shared.Physics.BoneColliderMath.ExtractRotation(m);
        position = m.GetTranslation() + Vector3.Transform(s.Offset, br).ToDouble();
        var fit = s.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(s.Rotation) : Quaternion.Identity;
        rotation = Quaternion.Normalize(Quaternion.Concatenate(fit, br));
        return true;
    }

    /// <summary>Puts the selected socket at a world pose (a gizmo drag), stored as offset / rotation in its bone's frame.</summary>
    public bool SetSocketWorld(Vector3D<double> position, Quaternion rotation)
    {
        if (CurrentSocket is not { } s || !_boneLookup.TryGetValue(s.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone)) return false;
        var m = SkeletonHierarchy.ComputeWorldMatrix(bone);
        var br = Asswipe.Shared.Physics.BoneColliderMath.ExtractRotation(m);
        var inv = Quaternion.Inverse(br);
        s.Offset = Vector3.Transform((position - m.GetTranslation()).ToFloat(), inv);
        s.Rotation = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Normalize(rotation), inv));
        _socketsDirty = true;
        _applyPending = true;
        _uiDirty = true;
        return true;
    }

    /// <summary>Sets the selected socket's scale (a gizmo scale drag); pieces worn there grow or shrink with it.</summary>
    public bool SetSocketScale(Vector3 scale)
    {
        if (CurrentSocket is not { } s) return false;
        s.Scale = ArmorSocket.SafeScaleOf(scale);
        _socketsDirty = true;
        _applyPending = true;
        _uiDirty = true;
        return true;
    }

    /// <summary>World pose of socket <paramref name="index"/> (tests).</summary>
    public bool TrySocketWorld(int index, out Vector3D<double> position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        return index >= 0 && index < _sockets.Count && TrySocketWorld(_sockets[index], out position, out rotation);
    }

    /// <summary>World pose of a slot of the piece worn at the selected armor's socket.</summary>
    public bool TrySlotWorld(int slot, out Vector3D<double> position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        if (CurrentArmor is not { } a || _inventory.AppliedTo(_view.Preview) is not { } applied || !applied.PiecesBySocket.TryGetValue(a.Socket, out var piece)) return false;
        return _inventory.TrySlotWorld(piece, slot, out position, out rotation);
    }

    private void UpdateHover()
    {
        _hover = (-1, -1);
        if (CurrentSocket is { } cs && TrySocketWorld(cs, out var gp, out var gr))
        {
            var gs = cs.SafeScale;
            if (Gizmo.Update(ref gp, ref gr, ref gs, CameraPosition, !Input.IsMouseCapturedByUi))
            {
                if (Gizmo.Active >= TransformGizmo.Handle.ScaleX) SetSocketScale(gs);
                else SetSocketWorld(gp, gr);
            }
            if (Gizmo.Dragging || Gizmo.Hover != TransformGizmo.Handle.None) return;
        }
        if (Input.IsMouseCapturedByUi || !EditorViewport.TryMouseRay(out var origin, out var dir)) return;
        float best = 0.035f;
        for (int i = 0; i < _sockets.Count; i++)
            if (TrySocketWorld(_sockets[i], out var p, out _) && RayDistance(origin, dir, p) is var d && d < best) { best = d; _hover = (i, -1); }
        if (CurrentContainer is { } c)
            for (int i = 0; i < c.Slots.Count; i++)
                if (TrySlotWorld(i, out var p, out _) && RayDistance(origin, dir, p) is var d && d < best) { best = d; _hover = (-1, i); }
        if (Input.IsMouseButtonPressed(MouseButton.Left))
        {
            if (_hover.Socket >= 0) { _socket = _hover.Socket; SyncSelection(fromArmor: false); }
            else if (_hover.Slot >= 0) SelectSlot(_hover.Slot);
            _uiDirty = true;
        }
    }

    /// <summary>Distance from <paramref name="p"/> to the ray, scaled to roughly a screen-space tolerance (per metre away).</summary>
    private static float RayDistance(Vector3D<double> origin, Vector3 dir, Vector3D<double> p)
    {
        Vector3 v = (p - origin).ToFloat();
        float t = Vector3.Dot(v, dir);
        if (t <= 0f) return float.MaxValue;
        return (v - dir * t).Length() / t;
    }

    private void Axes(Vector3D<double> p, Quaternion r, float len, float size, Vector4? tint = null)
    {
        _view.Line(_overlay, p, p + (Vector3.Transform(Vector3.UnitX, r) * len).ToDouble(), tint ?? new Vector4(1f, 0.3f, 0.3f, 1f), 3, size);
        _view.Line(_overlay, p, p + (Vector3.Transform(Vector3.UnitY, r) * len).ToDouble(), tint ?? new Vector4(0.3f, 1f, 0.3f, 1f), 3, size);
        _view.Line(_overlay, p, p + (Vector3.Transform(Vector3.UnitZ, r) * len * 1.6f).ToDouble(), tint ?? new Vector4(0.3f, 0.5f, 1f, 1f), 4, size);
    }

    private void DrawOverlay()
    {
        if (!_overlay.IsAlive()) return;
        _view.BeginDots(_overlay);
        if (_rigReady)
        {
            for (int i = 0; i < _sockets.Count; i++)
            {
                if (!TrySocketWorld(_sockets[i], out var p, out var r)) continue;
                bool sel = i == _socket;
                _view.Dot(_overlay, p, sel ? SelectedColor : _hover.Socket == i ? HoverColor : SocketColor, sel ? 10f : 7f);
                if (sel) FitBox(p, r, _sockets[i].SafeScale);
            }
            if (CurrentContainer is { } c)
                for (int i = 0; i < c.Slots.Count; i++)
                {
                    if (!TrySlotWorld(i, out var p, out var r)) continue;
                    bool sel = i == _slot;
                    _view.Dot(_overlay, p, sel ? SelectedColor : _hover.Slot == i ? HoverColor : SlotColor, sel ? 9f : 6f);
                    // The stored item's +Z (blade / barrel) direction.
                    _view.Line(_overlay, p, p + (Vector3.Transform(Vector3.UnitZ, r) * 0.08f).ToDouble(), sel ? SelectedColor : SlotColor, 4, sel ? 3f : 2f);
                    if (sel) Axes(p, r, 0.05f, 2f);
                }
        }
        if (_rigReady && CurrentSocket is { } gs && TrySocketWorld(gs, out var gpos, out var grot)) Gizmo.Draw(_view.Pen, gpos, grot, CameraPosition);
        _view.EndDots();
    }

    /// <summary>
    /// The selected socket's reference fit: a 20 cm cube around its origin in the socket frame, scaled by the socket's
    /// scale, which is the room a piece authored at the reference size gets on this body.
    /// </summary>
    private void FitBox(Vector3D<double> p, Quaternion r, Vector3 scale)
    {
        Vector3 h = new Vector3(0.1f) * scale;
        Vector3D<double> Corner(int k) => p + Vector3.Transform(new Vector3((k & 1) != 0 ? h.X : -h.X, (k & 2) != 0 ? h.Y : -h.Y, (k & 4) != 0 ? h.Z : -h.Z), r).ToDouble();
        var color = SelectedColor with { W = 0.55f };
        for (int k = 0; k < 8; k++)
            for (int bit = 1; bit <= 4; bit <<= 1)
                if ((k & bit) == 0) _view.Pen.Line(Corner(k), Corner(k | bit), color, 1.2f);
    }

    private void RefreshUi()
    {
        _uiDirty = false;
        SetText(_status, _statusText);
        SetText(_protoLabel, _view.PreviewPrototype.Length > 0 ? _view.PreviewPrototype : "(none)");
        SetText(_invLabel, _working.ID + (_dirty ? " *" : ""));
        SetText(_gizmoSpaceButton, Gizmo.Local ? "Axes: socket" : "Axes: world");
        SetText(_socketLabel, (CurrentSocket is { } s ? $"{_socket + 1}/{_sockets.Count} {s.Name} ({s.Bone})" : $"-/{_sockets.Count}") + (_socketsDirty ? " *" : ""));
        SetText(_armorLabel, CurrentArmor is { } a ? $"{_armor + 1}/{_working.Armor.Count} {a.Item} @ {a.Socket}" : $"-/{_working.Armor.Count}");
        var c = CurrentContainer?.Slots;
        SetText(_containerLabel, CurrentArmor is { } ca
            ? c != null ? $"{ca.Item}: {c.Count} slots{(_containerDirty.Contains(ca.Item) ? " *" : "")}" : $"{ca.Item}: not a container (+ Slot makes it one)"
            : "(select worn armor)");
        if (CurrentSlot is { } slot && CurrentArmor is { } owner)
        {
            var item = ItemIn(owner.Socket, slot.Name);
            SetText(_slotLabel, $"{_slot + 1}/{c!.Count} {slot.Name}: {item?.Item ?? "empty"}");
        }
        else SetText(_slotLabel, c != null ? $"-/{c.Count}" : "-");
        SetText(_itemsLabel, _working.Items.Count == 0 ? "No items." :
            string.Join("\n", _working.Items.Take(4).Select(i => $"{i.Container}/{i.Slot}: {i.Item}")) + (_working.Items.Count > 4 ? $"\n+{_working.Items.Count - 4} more" : ""));
        SetText(_stepButton, _coarse ? "coarse" : "fine");
        _socketTable?.Sync(_socketTableWidget, _socketRows, _socketRow, _interaction.FocusedWidget);
        _slotTable?.Sync(_slotTableWidget, _slotRows, _slotRow, _interaction.FocusedWidget);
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
