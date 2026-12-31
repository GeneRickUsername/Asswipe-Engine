using System.Numerics;
using System.Text;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Physics;

/// <summary>
/// Serialization and auto-fitting for <see cref="RagdollProfilePrototype"/> (Skeleton Collider Editor).
/// Files go to <c>Assets/Prototypes/Ragdolls/&lt;id&gt;.yml</c>.
/// </summary>
public static class RagdollAuthoring
{
    public const string Folder = "Ragdolls";

    // ------------------------------------------------------------------------------------------------------------
    // Hierarchy helpers
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Nearest ancestor bone of <paramref name="bone"/> that has a collider in <paramref name="profile"/>, or null.</summary>
    public static string? FindParentBody(RagdollProfilePrototype profile, string bone, IReadOnlyDictionary<string, Entity> boneLookup)
    {
        if (!boneLookup.TryGetValue(bone, out var entity)) return null;
        Entity current = entity;
        for (int depth = 0; depth < SkeletonHierarchy.MaxDepth; depth++)
        {
            if (!SkeletonHierarchy.TryGetParent(current, out Entity parent) || !SkeletonHierarchy.IsAlive(parent)) return null;
            if (parent.Has<BoneComponent>())
            {
                string name = parent.Get<BoneComponent>().BoneName;
                if (!string.IsNullOrEmpty(name) && profile.Find(name) != null) return name;
            }
            current = parent;
        }
        return null;
    }

    /// <summary>Bodies ordered parents-first (by hierarchy depth), which joint creation relies on.</summary>
    public static List<BoneColliderDefinition> OrderParentsFirst(RagdollProfilePrototype profile, IReadOnlyDictionary<string, Entity> boneLookup)
    {
        int Depth(string bone)
        {
            if (!boneLookup.TryGetValue(bone, out var e)) return int.MaxValue;
            int d = 0;
            while (SkeletonHierarchy.TryGetParent(e, out var p) && d < SkeletonHierarchy.MaxDepth) { e = p; d++; }
            return d;
        }
        return profile.Bodies.OrderBy(b => Depth(b.Bone)).ToList();
    }

    // ------------------------------------------------------------------------------------------------------------
    // Auto-fit
    // ------------------------------------------------------------------------------------------------------------

    private sealed record FitRule(HitZone Zone, ColliderShapeKind Shape, float Radius, Vector3 BoxSection, float MassFraction,
        RagdollJointKind Joint, float Swing, float TwistMin, float TwistMax, float HingeMin = 0f, float HingeMax = 0f, float LeafLength = 0f);

    // Segment mass fractions after Dempster/Winter; radii for an adult ~1.8 m tall (scaled by the rig's height).
    private static readonly (string[] Tokens, FitRule Rule)[] Rules =
    {
        (new[] { "head" },                        new FitRule(HitZone.Head, ColliderShapeKind.Sphere, 0.105f, default, 0.07f, RagdollJointKind.Ball, 35f, -45f, 45f, LeafLength: 0.22f)),
        (new[] { "neck" },                        new FitRule(HitZone.Neck, ColliderShapeKind.Capsule, 0.055f, default, 0.011f, RagdollJointKind.Ball, 30f, -40f, 40f)),
        (new[] { "chest", "upper_chest", "spine2", "spine.002", "spine.003", "thorax" },
                                                  new FitRule(HitZone.Chest, ColliderShapeKind.Box, 0f, new Vector3(0.34f, 0f, 0.22f), 0.216f, RagdollJointKind.Ball, 20f, -20f, 20f)),
        (new[] { "spine", "spine1", "spine.001", "abdomen", "belly" },
                                                  new FitRule(HitZone.Abdomen, ColliderShapeKind.Box, 0f, new Vector3(0.30f, 0f, 0.20f), 0.139f, RagdollJointKind.Ball, 25f, -20f, 20f)),
        (new[] { "hips", "pelvis", "hip" },       new FitRule(HitZone.Pelvis, ColliderShapeKind.Box, 0f, new Vector3(0.32f, 0f, 0.22f), 0.142f, RagdollJointKind.None, 0f, 0f, 0f, LeafLength: 0.14f)),
        (new[] { "upper_arm", "upperarm", "arm" },new FitRule(HitZone.UpperArm, ColliderShapeKind.Capsule, 0.05f, default, 0.028f, RagdollJointKind.Ball, 85f, -60f, 60f)),
        (new[] { "forearm", "lowerarm" },         new FitRule(HitZone.LowerArm, ColliderShapeKind.Capsule, 0.042f, default, 0.016f, RagdollJointKind.Hinge, 0f, 0f, 0f, -10f, 130f)),
        (new[] { "hand" },                        new FitRule(HitZone.Hand, ColliderShapeKind.Capsule, 0.04f, default, 0.006f, RagdollJointKind.Ball, 60f, -30f, 30f, LeafLength: 0.09f)),
        (new[] { "thigh", "upperleg", "upleg" },  new FitRule(HitZone.UpperLeg, ColliderShapeKind.Capsule, 0.075f, default, 0.10f, RagdollJointKind.Ball, 75f, -30f, 30f)),
        (new[] { "shin", "calf", "lowerleg", "leg" }, new FitRule(HitZone.LowerLeg, ColliderShapeKind.Capsule, 0.055f, default, 0.0465f, RagdollJointKind.Hinge, 0f, 0f, 0f, -5f, 140f)),
        (new[] { "foot" },                        new FitRule(HitZone.Foot, ColliderShapeKind.Box, 0f, new Vector3(0.10f, 0f, 0.07f), 0.0145f, RagdollJointKind.Ball, 35f, -15f, 15f, LeafLength: 0.16f)),
    };

    /// <summary>Strips side suffixes (".L", "_R", "Left"...) and lower-cases a bone name for matching.</summary>
    public static string BaseName(string bone)
    {
        string s = bone.ToLowerInvariant();
        foreach (var suffix in new[] { ".l", ".r", "_l", "_r", ".left", ".right", "_left", "_right" })
            if (s.EndsWith(suffix, StringComparison.Ordinal)) { s = s[..^suffix.Length]; break; }
        foreach (var prefix in new[] { "left", "right", "l_", "r_", "mixamorig:" })
            if (s.StartsWith(prefix, StringComparison.Ordinal)) { s = s[prefix.Length..]; break; }
        return s.Trim('_', '.', ':');
    }

    /// <summary>What a bone with this name usually is and how it moves, or null for a name that isn't known.</summary>
    public static (HitZone Zone, BoneJointDefinition Joint)? UsualFor(string bone) => Match(bone) is not { } rule ? null : (rule.Zone, new BoneJointDefinition
    {
        Kind = rule.Joint, SwingLimitDegrees = rule.Swing, TwistMinDegrees = rule.TwistMin, TwistMaxDegrees = rule.TwistMax, HingeMinDegrees = rule.HingeMin, HingeMaxDegrees = rule.HingeMax,
    });

    private static FitRule? Match(string bone)
    {
        string b = BaseName(bone);
        foreach (var (tokens, rule) in Rules)
            foreach (var token in tokens)
                if (b == token) return rule;
        return null;
    }

    /// <summary>
    /// Builds a starting profile from the live skeleton under <paramref name="rigRoot"/>: capsules/boxes/spheres for the major
    /// humanoid bones (found by name), oriented along each bone towards its main child, sized from the rig's height, with
    /// typical joint limits and Dempster mass fractions. Fingers, toes, face and helper bones are skipped. Non-humanoid
    /// rigs (bugs, tails) get a capsule on every bone with children.
    /// </summary>
    public static RagdollProfilePrototype AutoFit(Entity rigRoot, string id, string? skeletonPrototype, float totalMass = 75f)
    {
        var profile = new RagdollProfilePrototype { ID = id, Skeleton = skeletonPrototype, TotalMass = totalMass };

        var bones = new List<Entity>();
        SkeletonHierarchy.CollectSubtree(rigRoot, bones, includeRoot: false, bonesOnly: true);
        if (bones.Count == 0) return profile;

        var names = new HashSet<string>(StringComparer.Ordinal);
        var world = new Dictionary<Entity, Silk.NET.Maths.Matrix4X4<double>>();
        double minY = double.MaxValue, maxY = double.MinValue;
        foreach (var bone in bones)
        {
            names.Add(bone.Get<BoneComponent>().BoneName ?? string.Empty);
            var m = SkeletonHierarchy.ComputeWorldMatrix(bone);
            world[bone] = m;
            var p = m.GetTranslation() - SkeletonHierarchy.ComputeWorldMatrix(rigRoot).GetTranslation();
            minY = Math.Min(minY, p.Y);
            maxY = Math.Max(maxY, p.Y);
        }

        // Head bones stop at the neck/head joint, so the skeleton is ~0.88 of standing height.
        float heightScale = Math.Clamp((float)((maxY - minY) / 0.88 / 1.8), 0.2f, 5f);
        bool humanoid = bones.Any(b => Match(b.Get<BoneComponent>().BoneName ?? string.Empty) is { Zone: HitZone.Pelvis or HitZone.Chest });

        foreach (var bone in bones)
        {
            string name = bone.Get<BoneComponent>().BoneName ?? string.Empty;
            if (name.Length == 0 || profile.Find(name) != null) continue;

            // Blender duplicate helpers ("thigh.L.001" next to "thigh.L").
            int dot = name.LastIndexOf('.');
            if (dot > 0 && name.Length - dot == 4 && int.TryParse(name[(dot + 1)..], out _))
            {
                string stripped = name[..dot];
                if (names.Contains(stripped) && Match(stripped) is { Zone: not HitZone.Abdomen and not HitZone.Chest }) continue;
            }

            FitRule? rule = Match(name);
            if (rule == null && humanoid) continue;

            var boneWorld = world[bone];
            Vector3D<double> head = boneWorld.GetTranslation();
            Quaternion boneRot = BoneColliderMath.ExtractRotation(boneWorld);

            // Main child: the farthest child bone (skips small side bones such as breasts or heels).
            Vector3D<double>? tail = null;
            double best = 0;
            foreach (var child in bones)
            {
                if (!SkeletonHierarchy.TryGetParent(child, out var parent) || parent != bone) continue;
                double dist = (world[child].GetTranslation() - head).Length;
                if (dist > best) { best = dist; tail = world[child].GetTranslation(); }
            }

            if (rule == null)
            {
                if (tail == null || best < 0.03) continue; // generic rigs: one capsule per bone that has a child
                rule = new FitRule(HitZone.Appendage, ColliderShapeKind.Capsule, (float)best * 0.18f, default, 0f, RagdollJointKind.Ball, 40f, -25f, 25f);
            }

            Vector3 dirLocal = Vector3.UnitY;
            float length;
            if (tail is { } t && best > 0.01)
            {
                Vector3 dirWorld = Vector3.Normalize((t - head).ToFloat());
                dirLocal = Vector3.Normalize(Vector3.Transform(dirWorld, Quaternion.Inverse(boneRot)));
                length = (float)best;
            }
            else
            {
                length = (rule.LeafLength > 0f ? rule.LeafLength : 0.1f) * heightScale;
            }

            // End bones whose children are small (a hand's finger roots): use the typical segment length along the bone.
            if (rule.LeafLength > 0f && length < rule.LeafLength * heightScale * 0.6f)
            {
                length = rule.LeafLength * heightScale;
                dirLocal = Vector3.UnitY;
            }

            var def = new BoneColliderDefinition
            {
                Bone = name,
                Shape = rule.Shape,
                Zone = rule.Zone,
                MassFraction = rule.MassFraction,
                Rotation = QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, dirLocal),
                Joint = new BoneJointDefinition
                {
                    Kind = rule.Joint,
                    SwingLimitDegrees = rule.Swing,
                    TwistMinDegrees = rule.TwistMin,
                    TwistMaxDegrees = rule.TwistMax,
                    HingeAxis = Vector3.UnitX,
                    HingeMinDegrees = rule.HingeMin,
                    HingeMaxDegrees = rule.HingeMax
                }
            };

            float radius = rule.Radius > 0f && rule.Zone != HitZone.Appendage ? rule.Radius * heightScale : rule.Radius;
            switch (rule.Shape)
            {
                case ColliderShapeKind.Sphere:
                    def.Radius = radius;
                    def.Length = 0f;
                    def.Offset = dirLocal * MathF.Min(length * 0.5f, radius);
                    break;
                case ColliderShapeKind.Box:
                    def.Size = new Vector3(rule.BoxSection.X * heightScale, length, rule.BoxSection.Z * heightScale);
                    def.Offset = dirLocal * (length * 0.5f);
                    break;
                default:
                    def.Radius = radius;
                    // Capsule caps add a radius at each end; keep the overall length at the bone's length.
                    def.Length = MathF.Max(0.01f, length - radius);
                    def.Offset = dirLocal * (length * 0.5f);
                    break;
            }

            profile.Bodies.Add(def);
        }

        // Generic rigs: split mass by volume. The first body in hierarchy order is the free root.
        if (!humanoid && profile.Bodies.Count > 0)
        {
            float total = profile.Bodies.Sum(BoneColliderMath.Volume);
            foreach (var body in profile.Bodies) body.MassFraction = total > 0f ? BoneColliderMath.Volume(body) / total : 1f / profile.Bodies.Count;
            profile.Bodies[0].Joint.Kind = RagdollJointKind.None;
        }

        return profile;
    }

    // ------------------------------------------------------------------------------------------------------------
    // YAML
    // ------------------------------------------------------------------------------------------------------------

    public static string ToYaml(RagdollProfilePrototype profile)
    {
        var sb = new StringBuilder();
        sb.Append("# Authored with the Skeleton Collider Editor. Offsets/sizes are metres in the bone's rotation frame (bone scale ignored).\n");
        sb.Append("- type: ragdollProfile\n");
        sb.Append("  id: ").Append(Quote(profile.ID)).Append('\n');
        if (profile.Skeleton.IsValid) sb.Append("  skeleton: ").Append(Quote(profile.Skeleton.Id!)).Append('\n');
        sb.Append("  totalMass: ").Append(F(profile.TotalMass)).Append('\n');
        sb.Append("  friction: ").Append(F(profile.Friction)).Append('\n');
        if (profile.Bodies.Count == 0) { sb.Append("  bodies: []\n"); return sb.ToString(); }

        sb.Append("  bodies:\n");
        foreach (var b in profile.Bodies)
        {
            sb.Append("  - bone: ").Append(Quote(b.Bone)).Append('\n');
            sb.Append("    shape: ").Append(b.Shape).Append('\n');
            sb.Append("    zone: ").Append(b.Zone).Append('\n');
            if (b.Shape == ColliderShapeKind.Box)
                sb.Append("    size: ").Append(V(b.Size)).Append('\n');
            else
            {
                sb.Append("    radius: ").Append(F(b.Radius)).Append('\n');
                if (b.Shape != ColliderShapeKind.Sphere) sb.Append("    length: ").Append(F(b.Length)).Append('\n');
            }
            sb.Append("    offset: ").Append(V(b.Offset)).Append('\n');
            sb.Append("    rotation: ").Append(Q(b.Rotation)).Append('\n');
            if (b.Scale != Vector3.One) sb.Append("    scale: ").Append(V(b.Scale)).Append('\n');
            sb.Append("    massFraction: ").Append(F(b.MassFraction)).Append('\n');
            var j = b.Joint;
            sb.Append("    joint:\n");
            sb.Append("      kind: ").Append(j.Kind).Append('\n');
            switch (j.Kind)
            {
                case RagdollJointKind.Ball:
                    sb.Append("      swingLimitDegrees: ").Append(F(j.SwingLimitDegrees)).Append('\n');
                    sb.Append("      twistMinDegrees: ").Append(F(j.TwistMinDegrees)).Append('\n');
                    sb.Append("      twistMaxDegrees: ").Append(F(j.TwistMaxDegrees)).Append('\n');
                    break;
                case RagdollJointKind.Hinge:
                    sb.Append("      hingeAxis: ").Append(V(j.HingeAxis)).Append('\n');
                    sb.Append("      hingeMinDegrees: ").Append(F(j.HingeMinDegrees)).Append('\n');
                    sb.Append("      hingeMaxDegrees: ").Append(F(j.HingeMaxDegrees)).Append('\n');
                    break;
            }
            if (MathF.Abs(j.Strength - 1f) > 1e-4f) sb.Append("      strength: ").Append(F(j.Strength)).Append('\n');
        }

        return sb.ToString();
    }

    public static string Save(RagdollProfilePrototype profile) => PrototypeFileWriter.Save(Folder, profile.ID, ToYaml(profile));

    /// <summary>Deep copy (the editor edits a copy and only registers it on save).</summary>
    public static RagdollProfilePrototype Clone(RagdollProfilePrototype src) => new()
    {
        ID = src.ID,
        Skeleton = src.Skeleton,
        TotalMass = src.TotalMass,
        Friction = src.Friction,
        Bodies = src.Bodies.Select(Clone).ToList()
    };

    public static BoneColliderDefinition Clone(BoneColliderDefinition b) => new()
    {
        Bone = b.Bone,
        Shape = b.Shape,
        Radius = b.Radius,
        Length = b.Length,
        Size = b.Size,
        Offset = b.Offset,
        Rotation = b.Rotation,
        Scale = b.Scale,
        MassFraction = b.MassFraction,
        Zone = b.Zone,
        Joint = new BoneJointDefinition
        {
            Kind = b.Joint.Kind,
            SwingLimitDegrees = b.Joint.SwingLimitDegrees,
            TwistMinDegrees = b.Joint.TwistMinDegrees,
            TwistMaxDegrees = b.Joint.TwistMaxDegrees,
            HingeAxis = b.Joint.HingeAxis,
            HingeMinDegrees = b.Joint.HingeMinDegrees,
            HingeMaxDegrees = b.Joint.HingeMaxDegrees,
            Strength = b.Joint.Strength
        }
    };
}
