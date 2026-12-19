using System.Numerics;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Animation;

/// <summary>Bakes compiled poses for one rig and keeps them until the pose or the skeleton changes.</summary>
public sealed class BakedPoseSet
{
    private readonly PoseCache _poses;
    private readonly Func<string, PosePrototype?> _prototypes;
    private readonly Dictionary<string, BakedPose> _baked = new(StringComparer.Ordinal);

    public RigSkeleton Skeleton { get; }

    /// <summary>Bakes done so far (tests: a cache hit does not bake again).</summary>
    public int BakeCount { get; private set; }

    public BakedPoseSet(RigSkeleton skeleton, PoseCache poses, Func<string, PosePrototype?> prototypes)
    {
        Skeleton = skeleton;
        _poses = poses;
        _prototypes = prototypes;
    }

    public bool TryGet(ProtoId<PosePrototype> id, out BakedPose baked)
    {
        baked = null!;
        if (!_poses.TryGet(id, out var compiled)) return false;
        var proto = _prototypes(compiled.Id);
        int handStamp = HandStamp(proto);
        if (_baked.TryGetValue(compiled.Id, out baked!) && baked.Revision == compiled.Revision && baked.HandStamp == handStamp) return true;
        baked = PoseBaking.Bake(Skeleton, compiled, proto, HandPose);
        baked.HandStamp = handStamp;
        _baked[compiled.Id] = baked;
        BakeCount++;
        return true;
    }

    public BakedPose? Get(ProtoId<PosePrototype> id) => TryGet(id, out var b) ? b : null;

    private CompiledPose? HandPose(string id) => !string.IsNullOrEmpty(id) && _poses.TryGet(id, out var hand) ? hand : null;

    private int HandStamp(PosePrototype? proto)
    {
        if (proto == null) return 0;
        // Which hand shapes and their revisions: picking another shape (the editor) or re-saving one bakes the pose again.
        int stamp = HashCode.Combine(proto.HandL ?? string.Empty, proto.HandR ?? string.Empty);
        if (HandPose(proto.HandL) is { } l) stamp = stamp * 31 + l.Revision + 1;
        if (HandPose(proto.HandR) is { } r) stamp = stamp * 31 + r.Revision + 7;
        return stamp;
    }

    /// <summary>Bakes a pose that is not in the cache (a snapshot) against this rig.</summary>
    public BakedPose Bake(CompiledPose pose) => PoseBaking.Bake(Skeleton, pose, null);

    public void Clear() => _baked.Clear();
}

