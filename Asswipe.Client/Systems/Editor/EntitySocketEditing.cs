using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.UI;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Inventory;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Physics;
using Asswipe.Shared.YAML;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The sockets of the entity in the Collider Editor, on static and skeletal models alike: panel sockets
/// (<see cref="PanelSocketsComponent"/>, standing in the entity's space) and armor sockets (<see cref="ArmorSocketsComponent"/>,
/// on a bone).
///
/// <para>Panel sockets can also be empties in the model, made in Blender (<see cref="ModelPanelSockets"/>). Those are listed too.
/// Changing one here writes it down on the entity, and what is written down counts instead of the model's socket of that name;
/// removing it again brings the model's back.</para>
/// </summary>
public sealed class EntitySocketEditing
{
    private const float PickRadiusPx = 12f, ArmorSize = 0.12f, NormalLength = 0.3f;
    /// <summary>What the unnamed socket is called here, the one a panel goes in unless it asks for another.</summary>
    private const string DefaultName = "(default)";
    private static readonly Vector4 WrittenColor = new(0.3f, 0.9f, 0.5f, 0.9f);
    private static readonly Vector4 ModelColor = new(0.65f, 0.65f, 0.75f, 0.9f);
    private static readonly Vector4 SelectedColor = new(1.0f, 0.78f, 0.25f, 1.0f);
    private static readonly Vector4 HoverColor = new(1.0f, 0.3f, 0.25f, 1.0f);

    private readonly EditorViewport _view;
    private readonly TransformGizmo _gizmo;
    private readonly IReadOnlyDictionary<string, Entity> _bones;
    private readonly List<EditedSocket> _written = new(), _inModel = new();
    private readonly HashSet<EntitySocketKind> _changed = new();
    private bool _skeletal;

    /// <param name="bones">The preview's bones by name, filled in once its skeleton is there.</param>
    public EntitySocketEditing(EditorViewport view, TransformGizmo gizmo, IReadOnlyDictionary<string, Entity> bones)
    {
        _view = view;
        _gizmo = gizmo;
        _bones = bones;
    }

    /// <summary>Those written down, then the model's that none of them stands in for.</summary>
    public List<EditedSocket> All { get; } = new();
    public EditedSocket? Selected { get; private set; }
    public int SelectedIndex => Selected == null ? -1 : All.IndexOf(Selected);
    public bool Dirty => _changed.Count > 0;
    private EditedSocket? _hovered;

    private static string Shown(EditedSocket s) => s.Name.Length > 0 ? s.Name : DefaultName;

    public static string Label(EditedSocket s) =>
        $"{Shown(s)}  {s.Kind.ToString().ToLowerInvariant()}{(s.Bone.Length > 0 ? " on " + s.Bone : "")}{(s.FromModel ? "  (from the model)" : "")}";

    // ---------------------------------------------------------------------------------------------------------
    // Loading and saving
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>Reads the sockets of a preview that was spawned just now: once it has run, the game has mixed the model's in.</summary>
    public void Load(Entity preview, bool skeletal)
    {
        _skeletal = skeletal;
        _written.Clear();
        _inModel.Clear();
        _changed.Clear();
        Selected = _hovered = null;
        if (preview.Has<ArmorSocketsComponent>())
            _written.AddRange((preview.Get<ArmorSocketsComponent>().Sockets ?? new()).Select(s => new EditedSocket
            {
                Kind = EntitySocketKind.Armor, Name = s.Name, Bone = s.Bone, Position = s.Offset, Rotation = s.SafeRotation, Scale = s.SafeScale
            }));
        _written.AddRange(PanelSockets.Of(preview).Select(s => Edited(s, false)));
        if (preview.Has<LoadMeshComponent>()) _inModel.AddRange(PanelSockets.InModel(preview.Get<LoadMeshComponent>()).Select(s => Edited(s, true)));
        Together();
        Select(All.Count > 0 ? 0 : -1);
    }

    private static EditedSocket Edited(PanelSocket s, bool fromModel) => new()
    {
        Kind = EntitySocketKind.Panel, Name = s.Name ?? string.Empty, Position = s.Center, Rotation = PanelSocketAuthoring.RotationOf(s), FromModel = fromModel
    };

    /// <summary>Writes the kinds that changed onto the entity's prototype. Returns the file.</summary>
    public string Save(PrototypeManager proto, string entityId)
    {
        string path = string.Empty;
        foreach (var kind in _changed.ToArray())
        {
            var those = _written.Where(s => s.Kind == kind).ToList();
            string text, component;
            if (kind == EntitySocketKind.Panel)
            {
                path = PanelSocketAuthoring.Save(entityId, those.Select(s => PanelSocketAuthoring.At(s.Name, s.Position, s.Rotation)).ToList(), out text);
                component = PanelSocketAuthoring.ComponentName;
            }
            else
            {
                path = InventoryAuthoring.SaveSockets(entityId, those.Select(s => new ArmorSocket
                    { Name = s.Name, Bone = s.Bone, Offset = s.Position, Rotation = s.Rotation, Scale = s.Scale }).ToList(), out text);
                component = InventoryAuthoring.SocketsComponentName;
            }
            proto.ReloadEntityComponent(entityId, component, text);
            _changed.Remove(kind);
        }
        return path;
    }

    /// <summary>What was written down, and which kinds are not saved yet.</summary>
    public (List<EditedSocket> Written, HashSet<EntitySocketKind> Changed) State
    {
        get => (_written, _changed);
        set
        {
            int at = SelectedIndex;
            // Every kind that is different now has to be saved again.
            _changed.UnionWith(value.Changed.Concat(_written.Concat(value.Written).Select(s => s.Kind)));
            _written.Clear();
            _written.AddRange(value.Written);
            Together();
            Select(Math.Min(at, All.Count - 1));
        }
    }

    /// <summary>Marks all sockets clean (after undoing back to the saved state).</summary>
    public void ClearDirty() => _changed.Clear();

    private void Together()
    {
        All.Clear();
        All.AddRange(_written);
        All.AddRange(_inModel.Where(m => !_written.Any(w => w.Kind == m.Kind && PanelSockets.SameName(w.Name, m.Name))));
    }

    // ---------------------------------------------------------------------------------------------------------
    // Editing
    // ---------------------------------------------------------------------------------------------------------

    public void Select(int index) => Selected = index >= 0 && index < All.Count ? All[index] : null;

    /// <summary>Adds one: on <paramref name="bone"/> for armor when the model has a skeleton, otherwise a panel's in front of the middle of the model.</summary>
    public EditedSocket Add(string bone, Vector3 front)
    {
        var kind = _skeletal && bone.Length > 0 ? EntitySocketKind.Armor : EntitySocketKind.Panel;
        var socket = new EditedSocket { Kind = kind, Bone = kind == EntitySocketKind.Armor ? bone : string.Empty, Position = kind == EntitySocketKind.Armor ? Vector3.Zero : front };
        // A machine's first panel socket is its unnamed, default one.
        socket.Name = kind == EntitySocketKind.Panel && !All.Any(s => s.Kind == kind) ? string.Empty : FreeName(kind);
        _written.Add(socket);
        Wrote(socket);
        return socket;
    }

    /// <summary>Removes the selected one. False for the model's own, which can only be removed in the model.</summary>
    public bool Remove()
    {
        if (Selected is not { FromModel: false } gone) return false;
        int at = SelectedIndex;
        _written.Remove(gone);
        _changed.Add(gone.Kind);
        Together();
        Select(Math.Min(at, All.Count - 1));
        return true;
    }

    /// <summary>Changes the selected one. The model's own is written down first.</summary>
    private void Change(Action<EditedSocket> change)
    {
        if (Selected is not { } socket) return;
        if (socket.FromModel)
        {
            socket = socket.Clone();
            socket.FromModel = false;
            _written.Add(socket);
        }
        change(socket);
        Wrote(socket);
    }

    private void Wrote(EditedSocket socket)
    {
        _changed.Add(socket.Kind);
        Together();
        Selected = socket;
    }

    private string FreeName(EntitySocketKind kind)
    {
        for (int i = 1; ; i++)
            if (!Taken(kind, "socket" + i, null)) return "socket" + i;
    }

    private bool Taken(EntitySocketKind kind, string name, EditedSocket? but) => All.Any(s => s != but && s.Kind == kind && PanelSockets.SameName(s.Name, name));

    /// <summary>False when another socket has that name.</summary>
    public bool Rename(string name)
    {
        name = name.Trim();
        if (name.Equals(DefaultName, StringComparison.OrdinalIgnoreCase)) name = string.Empty;
        if (Selected is not { } socket || Taken(socket.Kind, name, socket)) return false;
        Change(s => s.Name = name);
        return true;
    }

    /// <summary>The property table's rows for the selected socket.</summary>
    public void AddRows(List<PropertyTable.Row> rows)
    {
        if (Selected is not { } socket) return;
        if (_skeletal && !socket.FromModel)
            rows.Add(PropertyTable.Row.Of("Kind", () => socket.Kind, SetKind));
        else rows.Add(new PropertyTable.Row("Kind", () => socket.Kind.ToString()));
        rows.Add(new PropertyTable.Row("Name", () => Shown(socket), SetText: Rename));
        if (socket.Kind == EntitySocketKind.Armor)
            rows.Add(PropertyTable.Row.Of("Bone", () => socket.Bone, BoneNames, bone => Change(s => s.Bone = bone)));
        for (int i = 0; i < 3; i++)
        {
            int axis = i;
            rows.Add(new PropertyTable.Row("Position " + "XYZ"[axis], () => $"{socket.Position[axis]:0.000} m", v => Change(s => s.Position[axis] = v)));
        }
        foreach (var (name, axis) in new[] { ("pitch", 0), ("yaw", 1), ("roll", 2) })
            rows.Add(new PropertyTable.Row("Rotation " + name, () => $"{EditorAngles.Of(socket.Rotation)[axis]:0.#} deg",
                v => Change(s => s.Rotation = EditorAngles.With(s.Rotation, axis, v))));
        if (socket.Kind == EntitySocketKind.Armor)
            for (int i = 0; i < 3; i++)
            {
                int axis = i;
                rows.Add(new PropertyTable.Row("Scale " + "XYZ"[axis], () => $"{socket.Scale[axis]:0.###}", v => Change(s => s.Scale[axis] = MathF.Max(_gizmo.MinScale, v))));
            }
        rows.Add(new PropertyTable.Row("Comes from", () => socket.FromModel ? "the model" : "the entity"));
    }

    private void SetKind(EntitySocketKind kind)
    {
        if (Selected is not { } socket || socket.Kind == kind) return;
        _changed.Add(socket.Kind);
        string name = Taken(kind, socket.Name, socket) ? FreeName(kind) : socket.Name;
        // It stays where it is, though what it is placed from is another thing.
        bool placed = TryPose(socket, out var position, out var rotation);
        Change(s =>
        {
            (s.Kind, s.Name, s.Scale) = (kind, name, Vector3.One);
            s.Bone = kind == EntitySocketKind.Armor ? BoneNames().FirstOrDefault() ?? string.Empty : string.Empty;
            if (placed) Place(s, position, rotation);
        });
    }

    private List<string> BoneNames() => _bones.Keys.OrderBy(b => b, StringComparer.OrdinalIgnoreCase).ToList();

    // ---------------------------------------------------------------------------------------------------------
    // Viewport
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>What a socket is placed from: its bone, or the entity. Only the entity's own scale moves a panel's socket.</summary>
    private bool TryFrame(EditedSocket s, out Vector3D<double> origin, out Quaternion rotation, out Vector3 scale)
    {
        (origin, rotation, scale) = (default, Quaternion.Identity, Vector3.One);
        var from = _view.Preview;
        if (s.Kind == EntitySocketKind.Armor && !_bones.TryGetValue(s.Bone, out from) || !SkeletonHierarchy.IsAlive(from)) return false;
        var world = SkeletonHierarchy.ComputeWorldMatrix(from);
        (origin, rotation) = (world.GetTranslation(), BoneColliderMath.ExtractRotation(world));
        if (s.Kind == EntitySocketKind.Panel) scale = from.Get<Asswipe.Shared.Components.TransformComponent>().Scale;
        return true;
    }

    public bool TryPose(EditedSocket s, out Vector3D<double> position, out Quaternion rotation)
    {
        bool known = TryFrame(s, out position, out var frame, out var scale);
        position += Vector3.Transform(s.Position * scale, frame).ToDouble();
        rotation = Quaternion.Normalize(Quaternion.Concatenate(s.Rotation, frame));
        return known;
    }

    private void Place(EditedSocket s, Vector3D<double> position, Quaternion rotation)
    {
        if (!TryFrame(s, out var origin, out var frame, out var scale)) return;
        var back = Quaternion.Inverse(frame);
        s.Position = Vector3.Transform((position - origin).ToFloat(), back) / Vector3.Max(scale, new Vector3(1e-4f));
        s.Rotation = Quaternion.Normalize(Quaternion.Concatenate(rotation, back));
    }

    /// <summary>The gizmo on the selected socket, and picking the others. True when a socket changed or another was picked.</summary>
    public bool Update(Vector3D<double> eye, bool blocked)
    {
        _hovered = null;
        if (Selected is { } socket && TryPose(socket, out var position, out var rotation))
        {
            var size = socket.Scale;
            _gizmo.ShowScale = socket.Kind == EntitySocketKind.Armor;
            if (_gizmo.Update(ref position, ref rotation, ref size, eye, !blocked))
            {
                Change(s => { Place(s, position, rotation); s.Scale = size; });
                return true;
            }
            if (_gizmo.Dragging || _gizmo.Hover != TransformGizmo.Handle.None) return false;
        }
        if (blocked) return false;

        float nearest = PickRadiusPx;
        foreach (var other in All)
        {
            if (!TryPose(other, out var at, out _) || !EditorViewport.TryProject(at, out var screen)) continue;
            float distance = Vector2.Distance(screen, Input.MousePosition);
            if (distance < nearest) (nearest, _hovered) = (distance, other);
        }
        if (_hovered == null || _hovered == Selected || !Input.IsMouseButtonPressed(MouseButton.Left)) return false;
        Selected = _hovered;
        return true;
    }

    public void Draw(Entity overlay, Vector3D<double> eye)
    {
        Span<Vector3D<double>> corners = stackalloc Vector3D<double>[4];
        foreach (var s in All)
        {
            if (!TryPose(s, out var at, out var rotation)) continue;
            var color = s == Selected ? SelectedColor : s == _hovered ? HoverColor : s.FromModel ? ModelColor : WrittenColor;
            Vector3 x = Vector3.Transform(Vector3.UnitX, rotation), y = Vector3.Transform(Vector3.UnitY, rotation), z = Vector3.Transform(Vector3.UnitZ, rotation);
            _view.Dot(overlay, at, color, 8f);
            if (s.Kind == EntitySocketKind.Panel)
            {
                // The panel's outline, the way it faces and its top.
                var half = BoardBays.HalfSize;
                for (int i = 0; i < 4; i++) corners[i] = at + (x * (i is 0 or 3 ? -half.X : half.X) + y * (i < 2 ? -half.Y : half.Y)).ToDouble();
                _view.Pen.Polyline(corners, color, 2f, closed: true);
                _view.Pen.Arrow(at, at + (z * NormalLength).ToDouble(), color);
                _view.Pen.Line(at, at + (y * half.Y).ToDouble(), color);
            }
            else if (s != Selected) _view.Pen.Axes(at, rotation, ArmorSize);
        }
        if (Selected is { } socket && TryPose(socket, out var center, out var turned)) _gizmo.Draw(_view.Pen, center, turned, eye);
    }
}
