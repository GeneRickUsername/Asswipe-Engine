using System.Numerics;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Animation;

/// <summary>
/// Where pose layers fetch a pose by id: the rig's baked pose (flattened, chains solved) when there is one, otherwise the
/// shared compiled pose. A <see cref="PoseCache"/> converts to a lookup without a bake.
/// </summary>
public readonly struct PoseLookup
{
    public readonly PoseCache Cache;
    public readonly BakedPoseSet? Baked;
    /// <summary>Fetch every pose reflected left to right (its <see cref="PoseCache.MirrorSuffix"/> twin).</summary>
    public readonly bool Mirror;

    public PoseLookup(PoseCache cache, BakedPoseSet? baked, bool mirror = false)
    {
        Cache = cache;
        Baked = baked;
        Mirror = mirror;
    }

    public bool TryGet(ProtoId<PosePrototype> id, out CompiledPose pose)
    {
        if (Mirror && id.IsValid) id = PoseCache.MirroredId(id.Id!);
        if (Baked != null && Baked.TryGet(id, out var baked))
        {
            pose = baked.Flatten(Baked.Skeleton);
            return true;
        }
        return Cache.TryGet(id, out pose);
    }

    public static implicit operator PoseLookup(PoseCache cache) => new(cache, null);
}

