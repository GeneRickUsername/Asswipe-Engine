using System.Numerics;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The parts that the body part editor works on. After a change they are joined again on another thread, so dragging a part
/// stays smooth, and the skin follows a moment later. Everything here is in the creature's own space.
/// </summary>
public sealed class CreatureAssembly(Func<string, MeshData> read)
{
    private readonly Dictionary<string, MeshData> _meshes = new();
    private readonly Dictionary<string, PartShape> _shapes = new();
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

    public void Touch() => _stale = true;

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
            var parts = new Dictionary<string, MeshData> { [now.Body.Id ?? string.Empty] = PartOf(now.Body.Id ?? string.Empty) };
            foreach (var joint in now.Parts) parts[joint.Part.Id ?? string.Empty] = PartOf(joint.Part.Id ?? string.Empty);
            _work = Task.Run(() =>
            {
                var problems = new Dictionary<int, string>();
                var mesh = CreatureMesh.Build(now, id => parts[id], out var sources, problems);
                return new CreatureBuild(mesh, sources.Select(s => s.Joint < 0 ? null : joints[s.Joint]).ToArray(), problems.ToDictionary(p => joints[p.Key], p => p.Value));
            });
        }
        return done;
    }

    private MeshData PartOf(string id) => _meshes.TryGetValue(id, out var known) ? known : _meshes[id] = read(id);

    public PartShape ShapeOf(string part) => _shapes.TryGetValue(part, out var known) ? known : _shapes[part] = PartShape.Of(PartOf(part));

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
        var root = skin - outward * (ShapeOf(joint.Part.Id ?? string.Empty).Radius * joint.Scale * size * rootDepth);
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
