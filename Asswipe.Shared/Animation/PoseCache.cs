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
/// Created by <see cref="Engine.Core"/> and injectable with <c>[Dependency]</c>.
/// </summary>
public sealed class PoseCache : EngineClass
{
    private readonly PrototypeManager _prototypes;
    private readonly Dictionary<string, CompiledPose> _compiled = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reportedMissing = new(StringComparer.Ordinal);

    /// <summary>Bumped whenever a pose is registered, replaced or invalidated.</summary>
    public int Revision { get; private set; }

    public PoseCache(PrototypeManager prototypes)
    {
        _prototypes = prototypes;
    }

    public int CompiledCount => _compiled.Count;

    public bool TryGet(ProtoId<PosePrototype> id, out CompiledPose pose)
    {
        string? key = id.Id;
        if (string.IsNullOrEmpty(key))
        {
            pose = null!;
            return false;
        }

        if (_compiled.TryGetValue(key, out pose!))
            return true;

        var proto = _prototypes.TryIndex<PosePrototype>(key);
        if (proto == null)
        {
            if (_reportedMissing.Add(key))
                LogWarning($"Pose '{key}' is not a loaded PosePrototype; it is skipped wherever it is referenced.");
            pose = null!;
            return false;
        }

        pose = Compile(proto, Revision);
        _compiled[key] = pose;
        return true;
    }

    public CompiledPose? Get(ProtoId<PosePrototype> id) => TryGet(id, out var pose) ? pose : null;

    /// <summary>All pose ids currently known to the registry (for editor pickers).</summary>
    public IEnumerable<string> EnumerateIds() => _prototypes.EnumeratePrototypes<PosePrototype>().Select(p => p.ID);

    /// <summary>Adds or replaces a pose at runtime (editor save / hot reload) and recompiles it immediately.</summary>
    public CompiledPose Register(PosePrototype proto)
    {
        ArgumentNullException.ThrowIfNull(proto);
        if (string.IsNullOrWhiteSpace(proto.ID))
            throw new ArgumentException("Pose prototype needs an id.", nameof(proto));

        _prototypes.RegisterDataPrototype(proto);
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
