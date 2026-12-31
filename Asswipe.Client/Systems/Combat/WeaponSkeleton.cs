using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;

namespace Asswipe.Client.Systems.Combat;

/// <summary>A weapon model's bones at rest, and where they and the sockets on them get to in a pose.</summary>
public sealed class WeaponSkeleton
{
    private sealed record Bone(string Parent, Matrix4x4 Local, Matrix4x4 World);

    private readonly Dictionary<string, Bone> _bones = new(StringComparer.Ordinal);

    public WeaponSkeleton(AssimpSkeletonData data) => Add(data.RootNode, string.Empty, Matrix4x4.Identity);

    private void Add(AssimpNodeData node, string parent, in Matrix4x4 above)
    {
        var world = node.Transformation * above;
        _bones[node.Name] = new Bone(parent, node.Transformation, world);
        foreach (var child in node.Children) Add(child, node.Name, world);
    }

    public IEnumerable<string> Bones => _bones.Keys;
    public Vector3 At(string bone) => _bones.TryGetValue(bone, out var b) ? b.World.Translation : Vector3.Zero;

    /// <summary>The bone's own transform (under its parent) in a pose. A hidden bone shrinks to a point.</summary>
    public bool TryLocal(string bone, IReadOnlyDictionary<string, BonePose> pose, out Vector3 position, out Quaternion rotation, out Vector3 scale)
    {
        position = default;
        rotation = Quaternion.Identity;
        scale = Vector3.One;
        if (!_bones.TryGetValue(bone, out var b)) return false;
        return Matrix4x4.Decompose(Local(b, bone, pose), out scale, out rotation, out position);
    }

    /// <summary>The bone in the weapon's frame in a pose; <paramref name="whole"/> for where it is even while it is hidden.</summary>
    public Matrix4x4 World(string bone, IReadOnlyDictionary<string, BonePose> pose, bool whole = false)
    {
        var world = Matrix4x4.Identity;
        for (int i = 0; i < 64 && _bones.TryGetValue(bone, out var b); i++)
        {
            world *= Local(b, bone, pose, whole);
            bone = b.Parent;
        }
        return world;
    }

    /// <summary>Where a socket is in the weapon's frame in a pose: it goes with its bone.</summary>
    public (Vector3 Position, Quaternion Rotation) Socket(WeaponSocketDefinition socket, IReadOnlyDictionary<string, BonePose> pose)
    {
        Quaternion turn = socket.Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(socket.Rotation) : Quaternion.Identity;
        if (socket.Bone.Length == 0 || !_bones.TryGetValue(socket.Bone, out var b) || !Matrix4x4.Invert(b.World, out var toBone)) return (socket.Position, turn);
        var moved = toBone * World(socket.Bone, pose, true);
        return (Vector3.Transform(socket.Position, moved), Quaternion.Normalize(Quaternion.Concatenate(turn, Quaternion.CreateFromRotationMatrix(moved))));
    }

    private static Matrix4x4 Local(Bone b, string name, IReadOnlyDictionary<string, BonePose> pose, bool whole = false)
    {
        if (!pose.TryGetValue(name, out var p)) return b.Local;
        // The pose is in the weapon's axes about the bone's own place; bring it into its parent's.
        Matrix4x4.Decompose(b.World, out _, out var worldTurn, out _);
        Matrix4x4.Decompose(b.Local, out var scale, out var turn, out var at);
        Quaternion parent = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(turn), worldTurn)), back = Quaternion.Inverse(parent);
        Quaternion inParent = Quaternion.Concatenate(Quaternion.Concatenate(parent, p.Turn), back);
        Vector3 boneScale = p.Hidden && !whole
            ? scale * 1e-4f
            : new Vector3(scale.X, scale.Y * Math.Clamp(p.Stretch, 0.15f, 2f), scale.Z);
        return Matrix4x4.CreateScale(boneScale) *
               Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Quaternion.Concatenate(turn, inParent))) *
               Matrix4x4.CreateTranslation(at + Vector3.Transform(p.Move, back));
    }
}
