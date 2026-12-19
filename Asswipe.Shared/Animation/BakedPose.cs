using System.Numerics;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Animation;

/// <summary>
/// A rig's bone list as the pose baker sees it: names, parents (index into the same arrays, -1 for a top bone), the rest
/// pose and, for top bones, the character-space matrix of whatever non-bone node they hang from (an armature node).
/// Character space is the rig root's local frame (+Z forward, +X left, +Y up), in the rig's own units.
/// </summary>
public sealed class RigSkeleton
{
    public string[] Names = Array.Empty<string>();
    public int[] Parents = Array.Empty<int>();
    public BonePoseSample[] Rest = Array.Empty<BonePoseSample>();
    /// <summary>Top bones only: character-space matrix (row vectors) of the bone's non-bone parent; identity otherwise.</summary>
    public Matrix4x4[] TopParent = Array.Empty<Matrix4x4>();
    /// <summary>The rig root's scale (effector targets are stored in metres, character space is in rig units).</summary>
    public Vector3 RootScale = Vector3.One;
    /// <summary>Joint limits by bone name (the rig's IK constraints), used when an authored pose is solved to its effectors.</summary>
    public readonly Dictionary<string, IKJointConstraintComponent> Constraints = new(StringComparer.Ordinal);

    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);

    public int Count => Names.Length;

    public void Build(IReadOnlyList<string> names, IReadOnlyList<int> parents, IReadOnlyList<BonePoseSample> rest, IReadOnlyList<Matrix4x4> topParent)
    {
        int n = names.Count;
        Names = new string[n];
        Parents = new int[n];
        Rest = new BonePoseSample[n];
        TopParent = new Matrix4x4[n];
        _index.Clear();
        for (int i = 0; i < n; i++)
        {
            Names[i] = names[i];
            Parents[i] = parents[i];
            Rest[i] = rest[i];
            TopParent[i] = topParent[i];
            _index.TryAdd(names[i], i);
        }
    }

    public bool TryFind(string bone, out int index) => _index.TryGetValue(bone, out index);

    public static Matrix4x4 Local(in BonePoseSample s) =>
        Matrix4x4.CreateScale(s.Scale) * Matrix4x4.CreateFromQuaternion(SafeNormalize(s.Rotation)) * Matrix4x4.CreateTranslation(s.Position);

    /// <summary>Character-space matrices of every bone for the given locals (parents always come before children).</summary>
    public void Forward(ReadOnlySpan<BonePoseSample> locals, Span<Matrix4x4> into)
    {
        for (int i = 0; i < Count; i++)
        {
            int p = Parents[i];
            into[i] = Local(locals[i]) * (p >= 0 ? into[p] : TopParent[i]);
        }
    }

    /// <summary>Character-space rotation of every bone (rotations only, so it is exact even under non-uniform scale).</summary>
    public void ForwardRotations(ReadOnlySpan<BonePoseSample> locals, Span<Quaternion> into)
    {
        for (int i = 0; i < Count; i++)
        {
            int p = Parents[i];
            Quaternion parent = p >= 0 ? into[p] : TopRotation(i);
            into[i] = SafeNormalize(Quaternion.Concatenate(SafeNormalize(locals[i].Rotation), parent));
        }
    }

    private Quaternion TopRotation(int i) =>
        Matrix4x4.Decompose(TopParent[i], out _, out Quaternion r, out _) ? SafeNormalize(r) : Quaternion.Identity;

    internal static Quaternion SafeNormalize(Quaternion q)
    {
        float l = q.LengthSquared();
        return l > 1e-12f && float.IsFinite(l) ? Quaternion.Normalize(q) : Quaternion.Identity;
    }
}

/// <summary>
/// A pose solved once into a full list of (bone, transform) entries for one rig: every bone of the skeleton has a local
/// <see cref="BonePoseSample"/> (the pose's value where it drives the bone, the rest value elsewhere), with the channels
/// the pose drives and its per-bone weight. Authored effectors (<see cref="PosePrototype.Effectors"/>) are solved with
/// FABRIK while baking, so the result is plain bone transforms: blending two baked poses is a per-bone lerp/slerp, with
/// no IK target moving through the body mid-transition.
/// </summary>
public sealed class BakedPose
{
    public string Id = string.Empty;
    public int Revision;
    public BonePoseSample[] Bones = Array.Empty<BonePoseSample>();
    public PoseChannels[] Channels = Array.Empty<PoseChannels>();
    /// <summary>0..1 per bone: how much of the bone the pose owns (0 = the pose leaves it to the layers below).</summary>
    public float[] Mask = Array.Empty<float>();
    /// <summary>Effectors that were solved into the bones (tests, editor).</summary>
    public int SolvedEffectors;
    /// <summary>Worst distance (rig units) between an effector and its target after the bake.</summary>
    public float EffectorError;
    /// <summary>Revisions of the hand-shape poses baked in (a re-saved hand shape bakes the pose again).</summary>
    public int HandStamp;
    /// <summary>Finger bones a hand-shape pose set (tests, editor).</summary>
    public int HandBones;
    public float BlendDuration = 0.15f;

    private CompiledPose? _flat;

    /// <summary>
    /// The baked pose as a <see cref="CompiledPose"/>: every bone it owns (its own bone entries, the bones its effector
    /// chains solved, the baked fingers) with its channels and mask as the weight. Layers that blend compiled poses
    /// through a body mask use this, so a pose saved as overrides + chains moves the chain bones there too. Built once.
    /// </summary>
    public CompiledPose Flatten(RigSkeleton rig)
    {
        if (_flat != null) return _flat;
        int count = 0;
        for (int i = 0; i < Bones.Length && i < rig.Count; i++)
            if (Mask[i] > 0f && Channels[i] != PoseChannels.None) count++;
        var flat = new CompiledPose
        {
            Id = Id,
            BlendDuration = BlendDuration,
            Revision = Revision,
            BoneNames = new string[count],
            Samples = new BonePoseSample[count],
            Channels = new PoseChannels[count],
            Weights = new float[count]
        };
        int k = 0;
        for (int i = 0; i < Bones.Length && i < rig.Count; i++)
        {
            if (Mask[i] <= 0f || Channels[i] == PoseChannels.None) continue;
            flat.BoneNames[k] = rig.Names[i];
            flat.Samples[k] = Bones[i];
            flat.Channels[k] = Channels[i];
            flat.Weights[k] = Mask[i];
            k++;
        }
        return _flat = flat;
    }
}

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

public static class PoseBaking
{
    [ThreadStatic] private static Vector3[]? _positions;
    [ThreadStatic] private static float[]? _lengths;
    [ThreadStatic] private static FabrikJointLimit[]? _limits;
    [ThreadStatic] private static List<int>? _chain;

    /// <summary>
    /// Step 1 of the pipeline: the pose's bone entries over the rest pose, then its effectors solved with FABRIK (joint
    /// limits from the rig's constraints), giving local transforms for every bone.
    /// </summary>
    public static BakedPose Bake(RigSkeleton rig, CompiledPose pose, PosePrototype? proto, Func<string, CompiledPose?>? handPoses = null)
    {
        int n = rig.Count;
        var baked = new BakedPose
        {
            Id = pose.Id,
            Revision = pose.Revision,
            BlendDuration = pose.BlendDuration,
            Bones = new BonePoseSample[n],
            Channels = new PoseChannels[n],
            Mask = new float[n],
        };

        for (int i = 0; i < n; i++)
        {
            baked.Bones[i] = rig.Rest[i];
            if (!pose.TryFind(rig.Names[i], out int k)) continue;
            var channels = pose.Channels[k];
            baked.Bones[i] = PoseMath.BlendSample(rig.Rest[i], pose.Samples[k], channels, 1f);
            baked.Channels[i] = channels;
            baked.Mask[i] = pose.Weights[k];
        }

        // Baked finger poses: the hand-shape pose's finger bones on each side replace the pose's own.
        if (proto != null && handPoses != null)
        {
            if (!string.IsNullOrEmpty(proto.HandL) && handPoses(proto.HandL) is { } left) baked.HandBones += ApplyHand(rig, baked, left, "hand.L");
            if (!string.IsNullOrEmpty(proto.HandR) && handPoses(proto.HandR) is { } right) baked.HandBones += ApplyHand(rig, baked, right, "hand.R");
        }

        if (proto?.Effectors is { Count: > 0 } effectors)
        {
            foreach (var effector in effectors)
                if (SolveEffector(rig, baked, effector)) baked.SolvedEffectors++;
        }

        return baked;
    }

    /// <summary>Every bone below <paramref name="handBone"/> takes the hand-shape pose's value where it keys one.</summary>
    private static int ApplyHand(RigSkeleton rig, BakedPose baked, CompiledPose hand, string handBone)
    {
        if (!rig.TryFind(handBone, out int root)) return 0;
        int count = 0;
        for (int i = 0; i < rig.Count; i++)
        {
            if (i == root || !IsBelow(rig, i, root) || !hand.TryFind(rig.Names[i], out int k)) continue;
            var channels = hand.Channels[k] & PoseChannels.Rotation; // fingers bend; their lengths stay the rig's
            if (channels == 0) continue;
            baked.Bones[i] = PoseMath.BlendSample(rig.Rest[i], hand.Samples[k], channels, 1f);
            baked.Channels[i] |= channels;
            baked.Mask[i] = MathF.Max(baked.Mask[i], hand.Weights[k]);
            count++;
        }
        return count;
    }

    private static bool IsBelow(RigSkeleton rig, int bone, int ancestor)
    {
        for (int b = rig.Parents[bone], guard = 0; b >= 0 && guard < 64; b = rig.Parents[b], guard++)
            if (b == ancestor) return true;
        return false;
    }

    private static bool SolveEffector(RigSkeleton rig, BakedPose baked, PoseEffectorEntry effector)
    {
        if (string.IsNullOrEmpty(effector.Bone) || !rig.TryFind(effector.Bone, out int end)) return false;
        if (!PoseMath.IsFinite(effector.Target)) return false;

        var chain = _chain ??= new List<int>(8);
        chain.Clear();
        int hops = effector.ParentHops > 0 ? effector.ParentHops : 2;
        bool bySource = !string.IsNullOrEmpty(effector.SourceBone);
        for (int b = end, h = 0; b >= 0 && h <= 16; b = rig.Parents[b], h++)
        {
            chain.Add(b);
            if (bySource ? rig.Names[b] == effector.SourceBone : h >= hops) break;
        }
        if (bySource && rig.Names[chain[^1]] != effector.SourceBone) return false;
        if (effector.HoldSource && chain.Count > 2) chain.RemoveAt(chain.Count - 1); // the source stays as posed
        if (chain.Count < 2) return false;
        chain.Reverse(); // root .. effector

        int n = rig.Count, c = chain.Count;
        Span<Matrix4x4> world = n <= 128 ? stackalloc Matrix4x4[n] : new Matrix4x4[n];
        Span<Quaternion> rot = n <= 128 ? stackalloc Quaternion[n] : new Quaternion[n];
        rig.Forward(baked.Bones, world);
        rig.ForwardRotations(baked.Bones, rot);

        if ((_positions?.Length ?? 0) < c)
        {
            _positions = new Vector3[Math.Max(16, c)];
            _lengths = new float[Math.Max(16, c)];
            _limits = new FabrikJointLimit[Math.Max(16, c)];
        }
        var positions = _positions.AsSpan(0, c);
        Span<Vector3> initial = c <= 32 ? stackalloc Vector3[c] : new Vector3[c];
        var limits = _limits.AsSpan(0, c);
        for (int j = 0; j < c; j++)
        {
            positions[j] = initial[j] = world[chain[j]].Translation;
            limits[j] = rig.Constraints.TryGetValue(rig.Names[chain[j]], out var constraint)
                ? FabrikJointLimit.From(constraint, rot[chain[j]])
                : default;
        }

        // Anatomical limits are measured from the rest pose under the parent (the chain's source parent does not move).
        int topBone = chain[0];
        Quaternion parentOfRoot = rig.Parents[topBone] >= 0 ? rot[rig.Parents[topBone]]
            : Matrix4x4.Decompose(rig.TopParent[topBone], out _, out var topRot, out _) ? RigSkeleton.SafeNormalize(topRot) : Quaternion.Identity;
        Span<Quaternion> chainRot = c <= 32 ? stackalloc Quaternion[c] : new Quaternion[c];
        Span<Quaternion> restLocal = c <= 32 ? stackalloc Quaternion[c] : new Quaternion[c];
        for (int j = 0; j < c; j++)
        {
            chainRot[j] = rot[chain[j]];
            restLocal[j] = RigSkeleton.SafeNormalize(rig.Rest[chain[j]].Rotation);
        }
        FabrikSolver.PrepareRestFrames(limits, positions, chainRot, restLocal, parentOfRoot);

        Vector3 scale = rig.RootScale;
        float s = MathF.Abs(scale.X) > 1e-6f ? scale.X : 1f;
        Vector3 target = effector.Target / s;
        float total = FabrikSolver.MeasureLengths(positions, _lengths);
        if (total <= FabrikSolver.Epsilon) return false;
        FabrikSolver.Solve(positions, _lengths.AsSpan(0, c - 1), target, 48, 1e-5f * MathF.Max(1f, total), limits);
        if (effector.Pole is { } pole && PoseMath.IsFinite(pole)) FabrikSolver.ApplyPole(positions, pole / s);

        // Write back as local rotations (positions never change, so bone lengths stay exact).
        int top = chain[0];
        Quaternion solvedParent = rig.Parents[top] >= 0 ? rot[rig.Parents[top]] : Quaternion.Identity;
        if (rig.Parents[top] < 0 && Matrix4x4.Decompose(rig.TopParent[top], out _, out var tp, out _)) solvedParent = RigSkeleton.SafeNormalize(tp);
        for (int j = 0; j < c; j++)
        {
            int b = chain[j];
            Quaternion newWorld;
            if (j < c - 1)
            {
                Quaternion delta = FabrikSolver.FromToRotation(initial[j + 1] - initial[j], positions[j + 1] - positions[j]);
                newWorld = Quaternion.Concatenate(rot[b], delta);
            }
            else if (effector.Rotation is { } r && PoseMath.IsFinite(r) && r.LengthSquared() > 1e-8f)
                newWorld = Quaternion.Normalize(r);
            else
                newWorld = Quaternion.Concatenate(RigSkeleton.SafeNormalize(baked.Bones[b].Rotation), solvedParent);

            Quaternion local = RigSkeleton.SafeNormalize(Quaternion.Concatenate(newWorld, Quaternion.Inverse(solvedParent)));
            if (j < c - 1 && limits[j].UsesRestFrame)
                local = FabrikSolver.ClampTwist(local, restLocal[j], limits[j].TwistMin, limits[j].TwistMax);
            var sample = baked.Bones[b];
            sample.Rotation = local;
            baked.Bones[b] = sample;
            baked.Channels[b] |= PoseChannels.Rotation;
            baked.Mask[b] = MathF.Max(baked.Mask[b], 1f);
            solvedParent = Quaternion.Concatenate(local, solvedParent);
        }

        rig.Forward(baked.Bones, world);
        baked.EffectorError = MathF.Max(baked.EffectorError, Vector3.Distance(world[end].Translation, target));
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Step 2: lerp between baked poses
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Interpolates directly between two baked poses (<paramref name="t"/> 0 = <paramref name="a"/>, 1 = <paramref name="b"/>,
    /// already shaped by the caller's curve or spring) and blends the result into the working bones by
    /// <paramref name="weight"/>. Every bone either pose owns is a straight lerp/slerp of the two full transforms, so a
    /// bone only one pose lists still travels between real values instead of being left wherever a layer put it.
    /// <paramref name="a"/> may be null: the working pose itself is then the start.
    /// </summary>
    public static void BlendBaked(Dictionary<string, BonePoseSample> working, RigSkeleton rig, BakedPose? a, BakedPose? b, float t, float weight = 1f)
        => BlendBaked(working, rig, a, b, t, weight, null);

    /// <summary>As above, only the bones <paramref name="mask"/> accepts (null = all).</summary>
    public static void BlendBaked(Dictionary<string, BonePoseSample> working, RigSkeleton rig, BakedPose? a, BakedPose? b, float t, float weight, Func<string, bool>? mask)
    {
        if (!float.IsFinite(t) || !float.IsFinite(weight) || MathF.Abs(weight) < 1e-4f) return;
        if (a == null && b == null) return;
        int n = rig.Count;
        for (int i = 0; i < n; i++)
        {
            if (mask != null && !mask(rig.Names[i])) continue;
            float ma = a?.Mask[i] ?? 0f, mb = b?.Mask[i] ?? 0f;
            if (ma <= 0f && mb <= 0f) continue;
            if (!working.TryGetValue(rig.Names[i], out var current)) continue;

            PoseChannels ch = (a?.Channels[i] ?? PoseChannels.None) | (b?.Channels[i] ?? PoseChannels.None);
            // A pose that does not own the bone contributes the working value at that end of the blend.
            var from = a != null && ma > 0f ? PoseMath.BlendSample(current, a.Bones[i], a.Channels[i] == PoseChannels.None ? ch : a.Channels[i], ma) : current;
            var to = b != null && mb > 0f ? PoseMath.BlendSample(current, b.Bones[i], b.Channels[i] == PoseChannels.None ? ch : b.Channels[i], mb) : current;
            var mixed = PoseMath.BlendSample(from, to, ch, t);
            working[rig.Names[i]] = PoseMath.BlendSample(current, mixed, ch, weight);
        }
    }

    /// <summary>Blends one baked pose into the working bones (a lerp from the working pose toward it).</summary>
    public static void BlendBaked(Dictionary<string, BonePoseSample> working, RigSkeleton rig, BakedPose? pose, float weight)
        => BlendBaked(working, rig, null, pose, 1f, weight);

    /// <summary>
    /// Piecewise lerp along an ordered list of baked keys at a continuous position <paramref name="s"/> (0 = keys[0],
    /// 1 = keys[1], ...): the stance chain idle -> crouch -> duck -> prone. Only the two neighbouring keys are ever mixed,
    /// so travelling from the first key to the last passes through every key in between.
    /// </summary>
    public static void BlendAlong(Dictionary<string, BonePoseSample> working, RigSkeleton rig, ReadOnlySpan<BakedPose?> keys, float s, float weight = 1f)
    {
        if (keys.Length == 0 || !float.IsFinite(s)) return;
        s = Math.Clamp(s, 0f, keys.Length - 1);
        int i = Math.Min((int)MathF.Floor(s), keys.Length - 2);
        if (i < 0) { BlendBaked(working, rig, keys[0], weight); return; }
        float t = s - i;
        BlendBaked(working, rig, keys[i], keys[i + 1], t, weight);
    }
}
