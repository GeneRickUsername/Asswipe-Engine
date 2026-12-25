using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Graphics.Overlay;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The Weapon Editor's skeletal weapon: where its sockets are while its parts move, and taking a part (or a bowstring) along with the
/// mouse. The parts themselves are worked by the <see cref="WeaponActionSimulator"/>, so what is pulled here cycles as it does in game.
/// </summary>
public sealed class WeaponBench(WeaponRigSystem rigs, WeaponActionSimulator sim)
{
    private const float PickRadiusPx = 14f;
    private static readonly Vector4 PartColor = new(0.45f, 0.95f, 0.55f, 1f);
    private static readonly Vector4 HeldColor = new(1f, 0.95f, 0.3f, 1f);
    private static readonly Vector4 LinkColor = new(1f, 0.55f, 0.2f, 0.9f);

    /// <summary>Something the mouse can take: where it is at rest, and how it goes for each metre of its travel.</summary>
    private readonly record struct Handle(int Part, Vector3 At, Vector3 Move);

    private readonly Dictionary<(WeaponRigSystem.Model Model, string Bone), Vector3> _middles = new();
    private Handle? _held;
    private float _from, _grabbed;

    public Entity Model { get; set; } = Entity.Null;
    public bool Dragging => _held != null;
    /// <summary>The part of the working parts tab, and the link of the links tab.</summary>
    public int Part, Link, Limb;

    private WeaponRigSystem.Model? Rig => sim.Definition is { } def ? rigs.ModelOf(def) : null;
    private IReadOnlyDictionary<string, BonePose> Pose(WeaponRigSystem.Model rig) => rigs.PoseOf(Entity.Null, Model, sim.Definition!, rig);

    public IReadOnlyList<string> Bones => Rig?.Skeleton.Bones.ToList() ?? new List<string>();

    /// <summary>A socket in the weapon's frame now. It goes with its bone.</summary>
    public (Vector3 Position, Quaternion Rotation) Socket(WeaponSocketDefinition socket) =>
        Rig is { } rig ? rig.Skeleton.Socket(socket, Pose(rig)) : (socket.Position, socket.Rotation);

    /// <summary>Puts a socket where it is to be seen now, whatever its bone is doing.</summary>
    public void MoveSocket(WeaponSocketDefinition socket, Vector3 position, Quaternion rotation)
    {
        (socket.Position, socket.Rotation) = (Vector3.Zero, Quaternion.Identity);
        var (at, turn) = Socket(socket);
        var back = Quaternion.Inverse(turn);
        socket.Position = Vector3.Transform(position - at, back);
        socket.Rotation = Quaternion.Normalize(Quaternion.Concatenate(rotation, back));
    }

    /// <summary>Where the arm's effector goes for the off hand, in the weapon's frame about its grip.</summary>
    public bool TryOffHand(Entity body, Vector3 grip, Quaternion look, Vector3 pouch, out Vector3 at, out Quaternion turn)
    {
        (at, turn) = (default, Quaternion.Identity);
        if (sim.Mechanism is not { } mechanism || Rig is not { } rig) return false;
        (at, turn) = FirearmViewSystem.OffHand(body, sim.Definition!, mechanism, rig, Pose(rig), sim.Firearm, grip, look, pouch);
        return true;
    }

    private List<Handle> Handles()
    {
        var handles = new List<Handle>();
        if (Rig is not { } rig || sim.Definition is not { } def) return handles;
        if (def.Bow is { } bow) handles.Add(new Handle(-1, rig.Skeleton.At(bow.Nock) - Vector3.UnitZ * sim.String.Pull, -Vector3.UnitZ));
        if (sim.Mechanism is not { } m || sim.Firearm.Mechanism is not { } state || state.X.Length != m.Parts.Count) return handles;
        for (int i = 0; i < m.Parts.Count; i++)
        {
            var part = m.Parts[i];
            if (part.Bone.Length == 0) continue;
            Vector3 middle = Middle(rig, part.Bone), pin = rig.Skeleton.At(part.Bone);
            var pose = WeaponPose.Moved(part, state.X[i]);
            Vector3 axis = part.Axis.LengthSquared() > 1e-8f ? Vector3.Normalize(part.Axis) : Vector3.UnitZ;
            handles.Add(part.Motion == MechanismMotion.Slide
                ? new Handle(i, middle + pose.Move, axis)
                : new Handle(i, pin + Vector3.Transform(middle - pin, pose.Turn), Vector3.Cross(axis, Vector3.Transform(middle - pin, pose.Turn)) / MathF.Max(1e-4f, part.Arm)));
        }
        return handles;
    }

    /// <summary>The middle of what a bone moves.</summary>
    private Vector3 Middle(WeaponRigSystem.Model rig, string bone)
    {
        if (_middles.TryGetValue((rig, bone), out var middle)) return middle;
        middle = rig.Skeleton.At(bone);
        if (rig.Bones.TryGetValue(bone, out uint slot))
        {
            Vector3 low = new(float.MaxValue), high = new(float.MinValue);
            foreach (var v in rig.Vertices)
                if (v.BoneIndices.X == slot && v.BoneWeights.X > 0.5f) (low, high) = (Vector3.Min(low, v.Position), Vector3.Max(high, v.Position));
            if (low.X <= high.X) middle = (low + high) * 0.5f;
        }
        return _middles[(rig, bone)] = middle;
    }

    /// <summary>Takes hold of a part under the mouse, moves it, and lets it go. True while the mouse is busy with one.</summary>
    public bool Update(in Vector3D<double> origin, Quaternion turn, bool allow)
    {
        if (_held is { } held)
        {
            if (!Input.IsMouseButtonDown(MouseButton.Left))
            {
                Release();
                return true;
            }
            if (Along(held, origin, turn, out float now)) Take(held.Part, _from + now - _grabbed);
            return true;
        }
        if (!allow || !Input.IsMouseButtonPressed(MouseButton.Left)) return false;
        float best = PickRadiusPx;
        foreach (var handle in Handles())
        {
            if (!EditorViewport.TryProject(origin + Vector3.Transform(handle.At, turn).ToDouble(), out var on, 100f)) continue;
            float d = Vector2.Distance(on, Input.MousePosition);
            if (d >= best || !Along(handle, origin, turn, out float at)) continue;
            best = d;
            _held = handle;
            _grabbed = at;
            _from = handle.Part < 0 ? sim.String.Pull : sim.Firearm.Mechanism!.X[handle.Part];
        }
        if (_held is { Part: >= 0 } part) Part = part.Part;
        return _held != null;
    }

    /// <summary>Moves a part (or with -1 the string) to a place in its travel, as the mouse does.</summary>
    public void Take(int part, float x)
    {
        if (part < 0) sim.HoldString(x);
        else sim.Hold(part, x);
    }

    public void Release()
    {
        _held = null;
        sim.LetGo();
        sim.Loose();
    }

    /// <summary>How far along the handle's way the mouse is: the point of that line nearest to the mouse's ray.</summary>
    private static bool Along(in Handle handle, in Vector3D<double> origin, Quaternion turn, out float x)
    {
        x = 0f;
        float scale = handle.Move.Length();
        if (scale < 1e-6f || !EditorViewport.TryMouseRay(out var eye, out var ray)) return false;
        Vector3 way = Vector3.Transform(handle.Move / scale, turn), to = (origin - eye).ToFloat() + Vector3.Transform(handle.At, turn);
        ray = Vector3.Normalize(ray);
        float b = Vector3.Dot(way, ray), across = 1f - b * b;
        if (across < 1e-3f) return false; // looking straight along it
        x = (b * Vector3.Dot(ray, to) - Vector3.Dot(way, to)) / across / scale;
        return float.IsFinite(x);
    }

    /// <summary>The parts' handles with the way they go, and the selected link as a line from one part to the other.</summary>
    public void Draw(OverlayPen pen, in Vector3D<double> origin, Quaternion turn, bool links)
    {
        var o = origin;
        Vector3D<double> World(Vector3 p) => o + Vector3.Transform(p, turn).ToDouble();
        var handles = Handles();
        foreach (var handle in handles)
        {
            bool lit = _held?.Part == handle.Part || _held == null && handle.Part == Part && handle.Part >= 0;
            pen.Point(World(handle.At), lit ? HeldColor : PartColor, lit ? 9f : 6f);
            if (lit && handle.Move.LengthSquared() > 1e-8f) pen.Arrow(World(handle.At), World(handle.At + Vector3.Normalize(handle.Move) * 0.05f), HeldColor);
        }
        if (!links || sim.Mechanism is not { } m || Link < 0 || Link >= m.Links.Count) return;
        int a = m.IndexOf(m.Links[Link].By), b = m.IndexOf(m.Links[Link].Part);
        if (handles.FindIndex(h => h.Part == b) is not (>= 0 and var on)) return;
        pen.Point(World(handles[on].At), LinkColor, 11f);
        if (handles.FindIndex(h => h.Part == a) is >= 0 and var by) pen.Arrow(World(handles[by].At), World(handles[on].At), LinkColor);
    }
}
