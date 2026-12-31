using System.Globalization;
using System.Numerics;
using System.Text;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Animation;
using Silk.NET.Maths;

namespace Asswipe.Shared.Animation;

/// <summary>
/// Pose capture and serialization used by the Animation Editor (and anything else that snapshots a rig):
/// live skeleton -> local bone samples -> <see cref="PosePrototype"/> -> YAML under <c>Assets/Prototypes/Poses</c>.
/// </summary>
public static class PoseAuthoring
{
    public const string PoseFolder = "Poses";

    /// <summary>Reads every bone's local transform under <paramref name="rigRoot"/> (first bone wins on duplicate names).</summary>
    public static void CaptureLocal(Entity rigRoot, Dictionary<string, BonePoseSample> into, List<Entity>? scratch = null)
    {
        into.Clear();
        scratch ??= new List<Entity>();
        scratch.Clear();
        SkeletonHierarchy.CollectSubtree(rigRoot, scratch, includeRoot: false, bonesOnly: true);

        foreach (var bone in scratch)
        {
            if (!bone.Has<TransformComponent>()) continue;
            string name = bone.Get<BoneComponent>().BoneName;
            if (string.IsNullOrEmpty(name) || into.ContainsKey(name)) continue;
            into[name] = ToSample(bone.Get<TransformComponent>());
        }
    }

    public static BonePoseSample ToSample(in TransformComponent transform) => new()
    {
        Position = new Vector3((float)transform.Position.X, (float)transform.Position.Y, (float)transform.Position.Z),
        Rotation = transform.Rotation.LengthSquared() > 1e-12f ? Quaternion.Normalize(transform.Rotation) : Quaternion.Identity,
        Scale = transform.Scale
    };

    /// <summary>
    /// Builds a pose from <paramref name="current"/> that stores only what differs from <paramref name="rest"/>:
    /// rotations beyond <paramref name="rotationEpsilonDegrees"/>, positions/scales beyond a relative epsilon.
    /// </summary>
    public static PosePrototype BuildPrototype(
        string id,
        string? skeletonPrototype,
        IReadOnlyDictionary<string, BonePoseSample> current,
        IReadOnlyDictionary<string, BonePoseSample> rest,
        IEnumerable<PoseEffectorEntry>? effectors = null,
        float rotationEpsilonDegrees = 0.05f,
        float blendDuration = 0.15f)
    {
        var proto = new PosePrototype
        {
            ID = id,
            Skeleton = skeletonPrototype,
            BlendDuration = blendDuration
        };

        float cosHalf = MathF.Cos(rotationEpsilonDegrees * MathF.PI / 360f);

        foreach (var (bone, sample) in current)
        {
            var entry = new PoseBoneEntry { Bone = bone };
            bool hasRest = rest.TryGetValue(bone, out var restSample);

            if (!hasRest || MathF.Abs(Quaternion.Dot(Quaternion.Normalize(sample.Rotation), Quaternion.Normalize(restSample.Rotation))) < cosHalf)
                entry.Rotation = Quaternion.Normalize(sample.Rotation);

            if (!hasRest || Differs(sample.Position, restSample.Position))
                entry.Position = sample.Position;

            if (hasRest && Differs(sample.Scale, restSample.Scale))
                entry.Scale = sample.Scale;

            if (entry.Rotation.HasValue || entry.Position.HasValue || entry.Scale.HasValue)
                proto.Bones.Add(entry);
        }

        proto.Bones.Sort((a, b) => string.CompareOrdinal(a.Bone, b.Bone));

        if (effectors != null)
            proto.Effectors.AddRange(effectors.Select(e => new PoseEffectorEntry { Bone = e.Bone, SourceBone = e.SourceBone, ParentHops = e.ParentHops, HoldSource = e.HoldSource, Target = e.Target, Rotation = e.Rotation, Pole = e.Pole }));

        return proto;
    }

    /// <summary>
    /// Builds a pose from exactly the bones the animator overrode and the effector chains: nothing is captured from the
    /// solved skeleton, so the bones the chains move are left to the chains (solved when the pose is baked) and every other
    /// bone keeps its rest transform.
    /// </summary>
    public static PosePrototype BuildFromOverrides(
        string id,
        string? skeletonPrototype,
        IEnumerable<PoseBoneEntry> overrides,
        IEnumerable<PoseEffectorEntry>? effectors = null,
        float blendDuration = 0.15f)
    {
        var proto = new PosePrototype { ID = id, Skeleton = skeletonPrototype, BlendDuration = blendDuration };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var o in overrides)
        {
            if (o == null || string.IsNullOrEmpty(o.Bone) || !seen.Add(o.Bone)) continue;
            if (!o.Rotation.HasValue && !o.Position.HasValue && !o.Scale.HasValue) continue;
            proto.Bones.Add(new PoseBoneEntry
            {
                Bone = o.Bone,
                Rotation = o.Rotation is { } r ? Quaternion.Normalize(r) : null,
                Position = o.Position,
                Scale = o.Scale,
                Weight = o.Weight
            });
        }
        proto.Bones.Sort((a, b) => string.CompareOrdinal(a.Bone, b.Bone));

        if (effectors != null)
            proto.Effectors.AddRange(effectors.Select(e => new PoseEffectorEntry { Bone = e.Bone, SourceBone = e.SourceBone, ParentHops = e.ParentHops, HoldSource = e.HoldSource, Target = e.Target, Rotation = e.Rotation, Pole = e.Pole }));

        return proto;
    }

    private static bool Differs(Vector3 a, Vector3 b)
    {
        float tolerance = 1e-4f * MathF.Max(1f, MathF.Max(a.Length(), b.Length()));
        return Vector3.DistanceSquared(a, b) > tolerance * tolerance;
    }

    /// <summary>Serializes in the project's prototype format (<c>- type: pose</c>), quaternions as exact [x, y, z, w].</summary>
    public static string ToYaml(PosePrototype pose)
    {
        var sb = new StringBuilder();
        sb.Append("# Authored with the Animation Editor. Bone values are local transforms; omitted channels keep the rest pose.\n");
        sb.Append("- type: pose\n");
        sb.Append("  id: ").Append(Quote(pose.ID)).Append('\n');
        if (pose.Skeleton.IsValid)
            sb.Append("  skeleton: ").Append(Quote(pose.Skeleton.Id!)).Append('\n');
        sb.Append("  blendDuration: ").Append(F(pose.BlendDuration)).Append('\n');
        if (!string.IsNullOrEmpty(pose.HandL))
            sb.Append("  handL: ").Append(Quote(pose.HandL)).Append('\n');
        if (!string.IsNullOrEmpty(pose.HandR))
            sb.Append("  handR: ").Append(Quote(pose.HandR)).Append('\n');

        if (pose.Bones.Count == 0)
        {
            sb.Append("  bones: []\n");
        }
        else
        {
            sb.Append("  bones:\n");
            foreach (var bone in pose.Bones)
            {
                sb.Append("  - bone: ").Append(Quote(bone.Bone)).Append('\n');
                if (bone.Rotation is { } r)
                    sb.Append("    rotation: [").Append(F(r.X)).Append(", ").Append(F(r.Y)).Append(", ").Append(F(r.Z)).Append(", ").Append(F(r.W)).Append("]\n");
                if (bone.Position is { } p)
                    sb.Append("    position: ").Append(V(p)).Append('\n');
                if (bone.Scale is { } s)
                    sb.Append("    scale: ").Append(V(s)).Append('\n');
                if (bone.Weight < 1f)
                    sb.Append("    weight: ").Append(F(bone.Weight)).Append('\n');
            }
        }

        if (pose.Effectors.Count > 0)
        {
            sb.Append("  effectors:\n");
            foreach (var e in pose.Effectors)
            {
                sb.Append("  - bone: ").Append(Quote(e.Bone)).Append('\n');
                if (!string.IsNullOrEmpty(e.SourceBone))
                    sb.Append("    sourceBone: ").Append(Quote(e.SourceBone)).Append('\n');
                sb.Append("    parentHops: ").Append(e.ParentHops.ToString(CultureInfo.InvariantCulture)).Append('\n');
                if (e.HoldSource)
                    sb.Append("    holdSource: true\n");
                sb.Append("    target: ").Append(V(e.Target)).Append('\n');
                if (e.Rotation is { } er)
                    sb.Append("    rotation: [").Append(F(er.X)).Append(", ").Append(F(er.Y)).Append(", ").Append(F(er.Z)).Append(", ").Append(F(er.W)).Append("]\n");
                if (e.Pole is { } pole)
                    sb.Append("    pole: ").Append(V(pole)).Append('\n');
            }
        }

        if (pose.Strike is { } strike)
        {
            sb.Append("  strike:\n");
            sb.Append("    band: ").Append(strike.Band.ToString()).Append('\n');
            sb.Append("    distance: ").Append(F(strike.Distance)).Append('\n');
            if (strike.EffectiveHeight is { } height)
                sb.Append("    effectiveHeight: ").Append(F(height)).Append('\n');
            if (strike.Radius > 0f)
            {
                sb.Append("    center: ").Append(V(strike.Center)).Append('\n');
                sb.Append("    radius: ").Append(F(strike.Radius)).Append('\n');
            }
            if (strike.ActiveTarget() is { Length: > 0 } target)
                sb.Append("    targetBone: ").Append(target).Append('\n');
            if (strike.Effectors.Count == 0) sb.Append("    effectors: []\n");
            else
            {
                sb.Append("    effectors:\n");
                foreach (var e in strike.Effectors)
                {
                    sb.Append("    - { bone: ").Append(Quote(e.Bone)).Append(", offset: ").Append(V(e.Offset));
                    // A weapon's tip lands the blow: without this a reload sends the hand where the tip should go.
                    if (e.BladeSpan != Vector3.Zero) sb.Append(", bladeSpan: ").Append(V(e.BladeSpan));
                    if (e.Tip != Vector3.Zero) sb.Append(", tip: ").Append(V(e.Tip));
                    sb.Append(" }\n");
                }
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Writes <paramref name="pose"/> to <c>&lt;prototypesDirectory&gt;/Poses/&lt;id&gt;.yml</c> (the directory the engine loads
    /// prototypes from) and returns the full path.
    /// </summary>
    public static string Save(PosePrototype pose, string prototypesDirectory = "Assets/Prototypes")
    {
        string fileName = SanitizeFileName(pose.ID);
        if (fileName.Length == 0)
            throw new ArgumentException($"Pose id '{pose.ID}' has no usable file name characters.");

        string directory = Path.GetFullPath(Path.Combine(prototypesDirectory, PoseFolder));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, fileName + ".yml");
        File.WriteAllText(path, ToYaml(pose));
        return path;
    }

    /// <summary>
    /// The repository's <c>Assets/Prototypes</c> when running from a build inside the source tree (found by walking up to
    /// the solution file), so authored poses land in source control instead of only in the build output's copy.
    /// Falls back to the working directory's <c>Assets/Prototypes</c>, which is where the engine loads prototypes from.
    /// </summary>
    public static string ResolveSourcePrototypesDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int depth = 0; dir != null && depth < 8; depth++, dir = dir.Parent)
        {
            if (dir.EnumerateFiles("*.slnx").Any() || dir.EnumerateFiles("*.sln").Any())
            {
                string candidate = Path.Combine(dir.FullName, "Assets", "Prototypes");
                if (Directory.Exists(candidate)) return candidate;
            }
        }

        return Path.GetFullPath(Path.Combine("Assets", "Prototypes"));
    }

    public static bool IsValidPoseId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.');

    public static string SanitizeFileName(string id) =>
        new string((id ?? string.Empty).Where(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.').ToArray()).Trim('.');

    // -------------------------------------------------------------------------------------------------------------
    // Rig frame: effector targets are stored relative to the rig root, rotated into its frame, unscaled (metres).
    // -------------------------------------------------------------------------------------------------------------

    public readonly record struct RigFrame(Vector3D<double> Origin, Quaternion Rotation)
    {
        public Vector3D<double> ToWorld(Vector3 local) => Origin + Vector3.Transform(local, Rotation).ToDouble();

        public Vector3 ToLocal(Vector3D<double> world) =>
            Vector3.Transform((world - Origin).ToFloat(), Quaternion.Inverse(Rotation));
    }

    public static RigFrame GetRigFrame(Entity rigRoot)
    {
        Matrix4X4<double> world = SkeletonHierarchy.ComputeWorldMatrix(rigRoot);
        Quaternion rotation = Quaternion.Identity;
        Entity current = rigRoot;
        for (int depth = 0; depth <= SkeletonHierarchy.MaxDepth && SkeletonHierarchy.IsAlive(current); depth++)
        {
            if (current.Has<TransformComponent>())
            {
                Quaternion local = current.Get<TransformComponent>().Rotation;
                if (local.LengthSquared() > 1e-12f) rotation = Quaternion.Concatenate(rotation, Quaternion.Normalize(local));
            }
            if (!SkeletonHierarchy.TryGetParent(current, out Entity parent)) break;
            current = parent;
        }

        return new RigFrame(world.GetTranslation(), rotation);
    }

    private static string F(float v) => (float.IsFinite(v) ? v : 0f).ToString("0.######", CultureInfo.InvariantCulture);
    private static string V(Vector3 v) => $"[{F(v.X)}, {F(v.Y)}, {F(v.Z)}]";
    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
