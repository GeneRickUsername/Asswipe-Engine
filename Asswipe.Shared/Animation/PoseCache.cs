using System.Numerics;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Animation;

/// <summary>
/// Compiled-pose cache over the prototype registry. <see cref="PosePrototype"/>s are loaded with every other prototype
/// at startup (no file I/O here); the first <see cref="TryGet"/> for an id flattens it into a <see cref="CompiledPose"/>
/// that every later call returns as-is. Animation systems call this per frame, so the hit path is a single dictionary
/// lookup with no allocation.
///
/// <see cref="Register"/> is the hot-reload path used by the Animation Editor: it replaces the prototype in the
/// registry, recompiles it and bumps <see cref="Revision"/>, so every rig picks the new pose up on its next evaluation.
/// Created by <see cref="Engine.Core"/>, which registers it for <c>[Dependency]</c>. Deliberately not an
/// <see cref="EngineClass"/>: that registers every instance it constructs, so a second cache (one without poses) would
/// replace the shared one in every system injected afterwards.
/// </summary>
public sealed class PoseCache
{
    private readonly PrototypeManager? _prototypes;
    private readonly Dictionary<string, CompiledPose> _compiled = new(StringComparer.Ordinal);
    private readonly HashSet<string> _generatedMirrors = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reportedMissing = new(StringComparer.Ordinal);

    /// <summary>Bumped whenever a pose is registered, replaced or invalidated.</summary>
    public int Revision { get; private set; }

    /// <param name="prototypes">Null: a cache without any poses.</param>
    public PoseCache(PrototypeManager? prototypes)
    {
        _prototypes = prototypes;
    }

    public int CompiledCount => _compiled.Count;

    public bool TryGet(ProtoId<PosePrototype> id, out CompiledPose pose)
    {
        string? key = id.Id;
        if (string.IsNullOrEmpty(key) || _prototypes == null)
        {
            pose = null!;
            return false;
        }

        if (_compiled.TryGetValue(key, out pose!))
            return true;

        var proto = _prototypes.TryIndex<PosePrototype>(key) ?? TryMirror(key);
        if (proto == null)
        {
            if (_reportedMissing.Add(key))
                _prototypes.LogWarning($"Pose '{key}' is not a loaded PosePrototype; it is skipped wherever it is referenced.");
            pose = null!;
            return false;
        }

        pose = Compile(proto, Revision);
        _compiled[key] = pose;
        return true;
    }

    /// <summary>
    /// Suffix of a mirrored pose id: <c>Walk_Apart_Mirror</c> is <c>Walk_Apart</c> reflected left to right (the .L and .R
    /// bones swapped, the character's X axis flipped). Locomotion keys only author the left-foot-forward half of a cycle; the
    /// right half is this mirror, so a two-key stride (feet apart, feet together) plays as a four-key loop.
    /// </summary>
    public const string MirrorSuffix = "_Mirror";

    /// <summary>The id of the reflected twin of a pose (and back: a mirrored id names its source).</summary>
    public static string MirroredId(string id) =>
        id.EndsWith(MirrorSuffix, StringComparison.Ordinal) ? id[..^MirrorSuffix.Length] : id + MirrorSuffix;

    /// <summary>
    /// Builds and registers the mirror of a loaded pose when <paramref name="key"/> names one (see <see cref="MirrorSuffix"/>),
    /// so it is an ordinary prototype from then on: the editor lists it, and rig bakes find its mirrored effectors.
    /// </summary>
    private PosePrototype? TryMirror(string key)
    {
        if (!key.EndsWith(MirrorSuffix, StringComparison.Ordinal)) return null;
        var source = _prototypes!.TryIndex<PosePrototype>(key[..^MirrorSuffix.Length]);
        if (source == null) return null;
        var mirrored = Mirror(source, key);
        _prototypes.RegisterDataPrototype(mirrored);
        _generatedMirrors.Add(key);
        return mirrored;
    }

    /// <summary>
    /// The left-right mirror of <paramref name="source"/>. This rig's bones are authored as mirror pairs (thigh.L's rest
    /// rotation is thigh.R's with Y and Z negated), so a local rotation mirrors to (x, -y, -z, w) on the opposite bone and a
    /// position or an effector target to (-x, y, z). Centre bones (hips, spine, chest, neck, head) mirror onto themselves.
    /// </summary>
    public static PosePrototype Mirror(PosePrototype source, string id)
    {
        var pose = new PosePrototype { ID = id, Skeleton = source.Skeleton, BlendDuration = source.BlendDuration, HandL = source.HandR, HandR = source.HandL };
        foreach (var b in source.Bones)
        {
            if (b == null) continue;
            pose.Bones.Add(new PoseBoneEntry
            {
                Bone = MirrorBoneName(b.Bone),
                Rotation = b.Rotation is { } q ? new Quaternion(q.X, -q.Y, -q.Z, q.W) : null,
                Position = b.Position is { } p ? new Vector3(-p.X, p.Y, p.Z) : null,
                Scale = b.Scale,
                Weight = b.Weight,
            });
        }
        foreach (var e in source.Effectors)
        {
            if (e == null) continue;
            pose.Effectors.Add(new PoseEffectorEntry
            {
                Bone = MirrorBoneName(e.Bone),
                SourceBone = MirrorBoneName(e.SourceBone),
                ParentHops = e.ParentHops,
                HoldSource = e.HoldSource,
                Target = new Vector3(-e.Target.X, e.Target.Y, e.Target.Z),
                Rotation = e.Rotation is { } r ? new Quaternion(r.X, -r.Y, -r.Z, r.W) : null,
                Pole = e.Pole is { } pv ? new Vector3(-pv.X, pv.Y, pv.Z) : null,
            });
        }
        if (source.Strike is { } strike)
        {
            pose.Strike = new PoseStrike { Band = strike.Band, Distance = strike.Distance,
                TargetBone = strike.ActiveTarget() is { Length: > 0 } target ? MirrorBoneName(target) : string.Empty };
            foreach (var e in strike.Effectors)
                if (e != null) pose.Strike.Effectors.Add(new PoseStrikeEffector { Bone = MirrorBoneName(e.Bone), Offset = new Vector3(-e.Offset.X, e.Offset.Y, e.Offset.Z), Tip = new Vector3(-e.Tip.X, e.Tip.Y, e.Tip.Z) });
        }
        return pose;
    }

    /// <summary>Swaps a ".L" / ".R" side tag (also before a ".001"-style suffix): thigh.L -> thigh.R.</summary>
    public static string MirrorBoneName(string bone)
    {
        if (string.IsNullOrEmpty(bone)) return bone;
        return System.Text.RegularExpressions.Regex.Replace(bone, @"\.(L|R)(?=\.|$)", m => m.Value == ".L" ? ".R" : ".L");
    }

    public CompiledPose? Get(ProtoId<PosePrototype> id) => TryGet(id, out var pose) ? pose : null;

    /// <summary>All pose ids currently known to the registry (for editor pickers).</summary>
    public IEnumerable<string> EnumerateIds() =>
        _prototypes?.EnumeratePrototypes<PosePrototype>().Select(p => p.ID) ?? Enumerable.Empty<string>();

    /// <summary>Adds or replaces a pose at runtime (editor save / hot reload) and recompiles it immediately.</summary>
    public CompiledPose Register(PosePrototype proto)
    {
        ArgumentNullException.ThrowIfNull(proto);
        if (string.IsNullOrWhiteSpace(proto.ID))
            throw new ArgumentException("Pose prototype needs an id.", nameof(proto));
        if (_prototypes == null)
            throw new InvalidOperationException("This pose cache has no prototype registry to add poses to.");

        _prototypes.RegisterDataPrototype(proto);
        _generatedMirrors.Remove(proto.ID);
        string mirrorId = proto.ID + MirrorSuffix;
        if (_generatedMirrors.Contains(mirrorId))
        {
            _prototypes.RegisterDataPrototype(Mirror(proto, mirrorId));
            _compiled.Remove(mirrorId);
        }
        Revision++;
        var compiled = Compile(proto, Revision);
        _compiled[proto.ID] = compiled;
        _reportedMissing.Remove(proto.ID);
        return compiled;
    }

    /// <summary>Drops a compiled pose so it is rebuilt from the registry on next use.</summary>
    public void Invalidate(string id)
    {
        if (_compiled.Remove(id)) Revision++;
        _reportedMissing.Remove(id);
    }

    public void Clear()
    {
        _compiled.Clear();
        _reportedMissing.Clear();
        Revision++;
    }

    public static CompiledPose Compile(PosePrototype proto, int revision = 0)
    {
        int count = 0;
        foreach (var entry in proto.Bones)
            if (IsUsable(entry)) count++;

        var pose = new CompiledPose
        {
            Id = proto.ID,
            BlendDuration = proto.BlendDuration > 0f ? proto.BlendDuration : 0.15f,
            BoneNames = new string[count],
            Samples = new BonePoseSample[count],
            Channels = new PoseChannels[count],
            Weights = new float[count],
            Revision = revision
        };

        int i = 0;
        foreach (var entry in proto.Bones)
        {
            if (!IsUsable(entry)) continue;

            PoseChannels channels = PoseChannels.None;
            var sample = CompiledPose.Identity;

            if (entry.Rotation is { } rotation && IsFinite(rotation) && rotation.LengthSquared() > 1e-8f)
            {
                sample.Rotation = Quaternion.Normalize(rotation);
                channels |= PoseChannels.Rotation;
            }
            if (entry.Position is { } position && IsFinite(position))
            {
                sample.Position = position;
                channels |= PoseChannels.Position;
            }
            if (entry.Scale is { } scale && IsFinite(scale))
            {
                sample.Scale = scale;
                channels |= PoseChannels.Scale;
            }

            pose.BoneNames[i] = entry.Bone;
            pose.Samples[i] = sample;
            pose.Channels[i] = channels;
            pose.Weights[i] = float.IsFinite(entry.Weight) ? Math.Clamp(entry.Weight, 0f, 1f) : 1f;
            i++;
        }

        return pose;
    }

    private static bool IsUsable(PoseBoneEntry? entry) =>
        entry != null && !string.IsNullOrWhiteSpace(entry.Bone) &&
        (entry.Rotation.HasValue || entry.Position.HasValue || entry.Scale.HasValue);

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    private static bool IsFinite(Quaternion q) => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);
}
