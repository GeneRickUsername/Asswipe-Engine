using System.Numerics;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The parts that the body part editor works on. After a change they are joined again on another thread, so dragging a part
/// stays smooth, and the skin follows a moment later. Everything here is in the creature's own space.
/// </summary>
public sealed class CreatureAssembly(PrototypeManager protos, Func<string, MeshData> read)
{
    /// <summary>The parts that have the shape they were made in.</summary>
    private readonly Dictionary<string, MeshData> _meshes = new();
    private readonly Dictionary<CreatureJoint, PartShape> _shapes = new();
    private Task<CreatureBuild>? _work;
    private bool _stale;

    public CreaturePrototype Creature { get; private set; } = new();
    public List<CreatureJoint> Joints => Creature.Parts;
    public CreatureBuild? Last { get; private set; }
    /// <summary>The skin has every change in it.</summary>
    public bool Settled => !_stale && _work == null;

    public void Load(CreaturePrototype creature)
    {
        // What is still being joined is of the one before.
        (Creature, Last, _work) = (CreatureAuthoring.Clone(creature, creature.ID), null, null);
        _meshes.Clear();
        _shapes.Clear();
        Touch();
    }

    /// <summary>Goes on with this one. The skin stays as it is until the new one is joined.</summary>
    public void Change(CreaturePrototype creature)
    {
        Creature = creature;
        Touch();
    }

    public void Touch()
    {
        _stale = true;
        _shapes.Clear();
    }

    /// <summary>Once a frame. True when there is a new <see cref="Last"/>.</summary>
    /// <exception cref="InvalidOperationException">The body itself can't be made.</exception>
    public bool Step()
    {
        bool done = false;
        if (_work is { IsCompleted: true } work)
        {
            _work = null;
            Last = work.GetAwaiter().GetResult();
            done = true;
        }
        if (_stale && _work == null)
        {
            _stale = false;
            var joints = Joints.ToArray();
            var now = CreatureAuthoring.Clone(Creature, Creature.ID);
            // The parts are read here, since the reader isn't made for two threads.
            var parts = new Dictionary<List<ClayBall>, MeshData>(ReferenceEqualityComparer.Instance) { [now.Shape] = PartOf(now.Body.Id, now.Shape) };
            foreach (var joint in now.Parts) parts[joint.Shape] = PartOf(joint.Part.Id, joint.Shape);
            _work = Task.Run(() =>
            {
                var problems = new Dictionary<int, string>();
                var mesh = CreatureMesh.Build(now, (_, shape) => parts[shape], out var sources, problems);
                return new CreatureBuild(mesh, sources.Select(s => s.Joint < 0 ? null : joints[s.Joint]).ToArray(), problems.ToDictionary(p => joints[p.Key], p => p.Value));
            });
        }
        return done;
    }

    private MeshData PartOf(string? part, List<ClayBall> shape)
    {
        string id = part ?? string.Empty;
        if (shape.Count == 0 && _meshes.TryGetValue(id, out var known)) return known;
        var mesh = CreatureMesh.PartOf(id, shape, protos, read);
        if (shape.Count == 0) _meshes[id] = mesh;
        return mesh;
    }

    public PartShape ShapeOf(CreatureJoint joint) => _shapes.TryGetValue(joint, out var known) ? known : _shapes[joint] = PartShape.Of(PartOf(joint.Part.Id, joint.Shape));

    // ------------------------------------------------------------------ clay

    /// <summary>The clay of a part, or of the body for null. Empty: it is a model.</summary>
    public IReadOnlyList<ClayBall> Clay(CreatureJoint? joint)
    {
        var shape = joint?.Shape ?? Creature.Shape;
        if (shape.Count > 0) return shape;
        var part = protos.TryIndex<CreaturePartPrototype>((joint?.Part ?? Creature.Body).Id ?? string.Empty);
        return part is { Mesh.Length: 0 } ? part.Balls : [];
    }

    /// <summary>Moves a ball of clay (in its part's space) and sets how thick it is. The rest of the creature hangs along.</summary>
    /// <param name="least">The thinnest it gets, and the least way to the next ball.</param>
    public void Shape(CreatureJoint? joint, int ball, Vector3 at, float radius, float least, float most)
    {
        var shape = joint?.Shape ?? Creature.Shape;
        // From here on this creature has its own.
        if (shape.Count == 0) shape.AddRange(CreatureAuthoring.Clone(Clay(joint)));
        for (int side = -1; side <= 1; side += 2)
        {
            if (ball + side < 0 || ball + side >= shape.Count) continue;
            var next = shape[ball + side].At;
            if (Vector3.Distance(at, next) >= least) continue;
            var way = at - next;
            at = next + (way.LengthSquared() > 1e-10f ? Vector3.Normalize(way) : Vector3.UnitY * -side) * least;
        }
        (shape[ball].At, shape[ball].Radius) = (at, Math.Clamp(radius, least, most));
        Touch();
    }

    // ------------------------------------------------------------------ places

    public bool TryPose(CreatureJoint joint, out Vector3 at, out Quaternion turn)
    {
        (at, turn) = (default, Quaternion.Identity);
        if (Last?.BoneAt(joint.Bone) is not { } bone) return false;
        at = Vector3.Transform(joint.Offset, bone);
        turn = Quaternion.Normalize(Quaternion.Concatenate(OrganShape.Turn(joint.Rotation), TurnOf(bone, out _)));
        return true;
    }

    /// <summary>Puts a joint somewhere, on the bone it has or another.</summary>
    public bool Place(CreatureJoint joint, Vector3 at, Quaternion turn, string? on = null)
    {
        if (Last?.BoneAt(on ?? joint.Bone) is not { } bone || !Matrix4x4.Invert(bone, out var back)) return false;
        joint.Bone = on ?? joint.Bone;
        joint.Offset = Vector3.Transform(at, back);
        joint.Rotation = Quaternion.Normalize(Quaternion.Concatenate(turn, Quaternion.Inverse(TurnOf(bone, out _))));
        return true;
    }

    /// <summary>Where a part goes when it is put on the skin under a ray: its root in the body, and the part straight out of it.</summary>
    public bool FindSpot(Vector3 from, Vector3 direction, CreatureJoint joint, float rootDepth, out PartSpot spot)
    {
        spot = default;
        if (Last is not { } last || !last.Hit(from, direction, out var skin, out var outward, out int on)) return false;
        string bone = last.Mesh.Skeleton!.BoneNames[on];
        TurnOf(last.BoneAt(bone) ?? Matrix4x4.Identity, out float size);
        var root = skin - outward * (ShapeOf(joint).Radius * joint.Scale * size * rootDepth);
        // The front of the part stays to the front, or to the top when it points forward itself.
        var front = MathF.Abs(outward.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitY;
        front = Vector3.Normalize(front - outward * Vector3.Dot(front, outward));
        var side = Vector3.Cross(outward, front);
        var turn = Quaternion.CreateFromRotationMatrix(new Matrix4x4(side.X, side.Y, side.Z, 0f, outward.X, outward.Y, outward.Z, 0f, front.X, front.Y, front.Z, 0f, 0f, 0f, 0f, 1f));
        spot = new PartSpot(skin, root, turn, bone);
        return true;
    }

    /// <summary>The bones of a part that was made bigger are bigger too.</summary>
    private static Quaternion TurnOf(Matrix4x4 bone, out float size)
    {
        bool sound = Matrix4x4.Decompose(bone, out var scale, out var turn, out _);
        size = sound ? scale.X : 1f;
        return sound ? turn : Quaternion.Identity;
    }
}
