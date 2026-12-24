using System.Numerics;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Arch.Core.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Systems.Physics;

/// <summary>The pose a sleeping ragdoll last wrote to its bones, to tell whether anything has moved them since.</summary>
public sealed class WrittenPose
{
    private readonly List<(Entity Bone, Vector3D<double> Position, Quaternion Rotation)> _bones = new();
    private Matrix4X4<double> _rig;

    public void Forget() => _bones.Clear();

    public void Remember(in Matrix4X4<double> rig, List<RagdollSystem.BodySlot> slots)
    {
        _rig = rig;
        _bones.Clear();
        foreach (var slot in slots)
        {
            if (!SkeletonHierarchy.IsAlive(slot.Bone)) continue;
            var t = slot.Bone.Get<TransformComponent>();
            _bones.Add((slot.Bone, t.Position, t.Rotation));
        }
    }

    public bool Holds(in Matrix4X4<double> rig)
    {
        if (_bones.Count == 0 || rig != _rig) return false;
        foreach (var (bone, position, rotation) in _bones)
        {
            if (!SkeletonHierarchy.IsAlive(bone)) return false;
            ref var t = ref bone.Get<TransformComponent>();
            if (t.Position != position || t.Rotation != rotation) return false;
        }
        return true;
    }
}
