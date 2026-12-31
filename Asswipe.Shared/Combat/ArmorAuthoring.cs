using Asswipe.Shared.Prototypes.Body;
using System.Numerics;
using System.Text;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.YAML;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Combat;

/// <summary>Save/copy helpers for <see cref="ArmorProfilePrototype"/> (Armor Editor).</summary>
public static class ArmorAuthoring
{
    public const string Folder = "Armor";

    public static string ToYaml(ArmorProfilePrototype profile)
    {
        var sb = new StringBuilder();
        sb.Append("# Authored with the Armor Editor. Plate normals are in the bone's rotation frame; layers are outermost first.\n");
        sb.Append("- type: armorProfile\n");
        sb.Append("  id: ").Append(Quote(profile.ID)).Append('\n');
        if (profile.Skeleton.IsValid) sb.Append("  skeleton: ").Append(Quote(profile.Skeleton.Id!)).Append('\n');
        if (profile.Plates.Count == 0) { sb.Append("  plates: []\n"); return sb.ToString(); }

        sb.Append("  plates:\n");
        foreach (var p in profile.Plates)
        {
            sb.Append("  - name: ").Append(Quote(p.Name)).Append('\n');
            if (p.Bone.Length > 0) sb.Append("    bone: ").Append(Quote(p.Bone)).Append('\n');
            if (p.Zones.Count > 0) sb.Append("    zones: [").Append(string.Join(", ", p.Zones)).Append("]\n");
            sb.Append("    normal: ").Append(V(p.Normal)).Append('\n');
            sb.Append("    coverageDegrees: ").Append(F(p.CoverageDegrees)).Append('\n');
            if (MathF.Abs(p.AngleDegrees) > 1e-4f) sb.Append("    angleDegrees: ").Append(F(p.AngleDegrees)).Append('\n');
            if (p.Order != 0) sb.Append("    order: ").Append(p.Order).Append('\n');
            if (p.Layers.Count == 0) { sb.Append("    layers: []\n"); continue; }
            sb.Append("    layers:\n");
            foreach (var l in p.Layers)
            {
                sb.Append("    - material: ").Append(Quote(l.Material.Id ?? string.Empty)).Append('\n');
                sb.Append("      thicknessMm: ").Append(F(l.ThicknessMm)).Append('\n');
                if (l.Porosity > 0f) sb.Append("      porosity: ").Append(F(l.Porosity)).Append('\n');
                if (l.GapMm2 > 0f) sb.Append("      gapMm2: ").Append(F(l.GapMm2)).Append('\n');
            }
        }
        return sb.ToString();
    }

    public static string Save(ArmorProfilePrototype profile) => PrototypeFileWriter.Save(Folder, profile.ID, ToYaml(profile));

    public static ArmorProfilePrototype Clone(ArmorProfilePrototype src) => new()
    {
        ID = src.ID,
        Skeleton = src.Skeleton,
        Plates = src.Plates.Select(Clone).ToList()
    };

    public static ArmorPlateDefinition Clone(ArmorPlateDefinition p) => new()
    {
        Name = p.Name,
        Bone = p.Bone,
        Zones = p.Zones.ToList(),
        Normal = p.Normal,
        CoverageDegrees = p.CoverageDegrees,
        AngleDegrees = p.AngleDegrees,
        Order = p.Order,
        Layers = p.Layers.Select(l => l.Clone()).ToList()
    };

    public static readonly string[] Presets = { "Plate", "Tactical", "Carapace", "Leather" };

    /// <summary>
    /// Builds a starting armor set over a ragdoll profile's colliders. <paramref name="boneRotation"/> gives each bone's
    /// world rotation (rest pose) so front/back plates can face the rig's <paramref name="forward"/>.
    /// Presets: Plate (armored foe), Tactical (aramid vest + ceramic front plate + helmet), Carapace (big bug: dorsal
    /// chitin, soft belly), Leather (light all-over).
    /// </summary>
    public static ArmorProfilePrototype Preset(string preset, string id, string? skeleton, RagdollProfilePrototype ragdoll,
        Func<string, Quaternion?> boneRotation, Vector3 forward, Vector3 up)
    {
        var profile = new ArmorProfilePrototype { ID = id, Skeleton = skeleton };
        foreach (var body in ragdoll.Bodies)
        {
            Quaternion rot = boneRotation(body.Bone) ?? Quaternion.Identity;
            Quaternion inv = Quaternion.Inverse(rot);
            Vector3 front = Vector3.Normalize(Vector3.Transform(forward, inv));
            Vector3 top = Vector3.Normalize(Vector3.Transform(up, inv));
            string name = body.Bone;

            void Add(string plateName, Vector3 normal, float coverage, float angle, int order, params (string Material, float Mm)[] layers) =>
                profile.Plates.Add(new ArmorPlateDefinition
                {
                    Name = plateName,
                    Bone = body.Bone,
                    Normal = normal,
                    CoverageDegrees = coverage,
                    AngleDegrees = angle,
                    Order = order,
                    Layers = layers.Select(l => new ArmorLayerDefinition { Material = l.Material, ThicknessMm = l.Mm }).ToList()
                });

            switch (preset)
            {
                case "Plate":
                    switch (body.Zone)
                    {
                        case HitZone.Head: Add($"Helmet ({name})", top, 180f, 15f, 1, ("HardenedSteel", 2f), ("Gambeson", 4f)); break;
                        case HitZone.Neck: Add($"Gorget ({name})", front, 180f, 0f, 1, ("MildSteel", 1.5f), ("Gambeson", 4f)); break;
                        case HitZone.Chest:
                            Add($"Breastplate ({name})", front, 80f, 10f, 1, ("HardenedSteel", 3f), ("Gambeson", 10f));
                            Add($"Backplate ({name})", -front, 80f, 0f, 1, ("MildSteel", 2f), ("Gambeson", 10f));
                            break;
                        case HitZone.Abdomen:
                            Add($"Plackart ({name})", front, 80f, 0f, 1, ("MildSteel", 2f), ("Gambeson", 10f));
                            Add($"Padding ({name})", -front, 100f, 0f, 0, ("Gambeson", 10f));
                            break;
                        case HitZone.Pelvis: Add($"Faulds ({name})", front, 180f, 0f, 1, ("MildSteel", 1.5f), ("Gambeson", 6f)); break;
                        case HitZone.Hand:
                        case HitZone.Foot: Add($"Gauntlet ({name})", front, 180f, 0f, 1, ("MildSteel", 1f), ("Leather", 3f)); break;
                        case HitZone.Other: break;
                        default: Add($"Limb plate ({name})", front, 180f, 0f, 1, ("MildSteel", 1.5f), ("Leather", 3f)); break;
                    }
                    break;

                case "Tactical":
                    switch (body.Zone)
                    {
                        case HitZone.Head: Add($"Helmet ({name})", top, 100f, 0f, 1, ("Aramid", 8f)); break;
                        case HitZone.Chest:
                            Add($"Front plate ({name})", front, 55f, 0f, 2, ("Ceramic", 8f), ("Aramid", 2f));
                            Add($"Vest ({name})", front, 180f, 0f, 1, ("Aramid", 6f));
                            break;
                        case HitZone.Abdomen: Add($"Vest ({name})", front, 180f, 0f, 1, ("Aramid", 6f)); break;
                        case HitZone.Hand: Add($"Gloves ({name})", front, 180f, 0f, 0, ("Leather", 1.5f)); break;
                        case HitZone.LowerLeg: Add($"Shin guard ({name})", front, 70f, 0f, 1, ("Aramid", 3f)); break;
                    }
                    break;

                case "Carapace":
                    switch (body.Zone)
                    {
                        case HitZone.Head: Add($"Head shell ({name})", top, 180f, 10f, 1, ("Chitin", 2.5f)); break;
                        case HitZone.Chest:
                        case HitZone.Abdomen:
                        case HitZone.Pelvis:
                        case HitZone.Tail: Add($"Dorsal shell ({name})", -front, 110f, 20f, 1, ("Chitin", 3f)); break; // belly stays soft
                        case HitZone.Other: break;
                        default: Add($"Leg shell ({name})", front, 180f, 0f, 1, ("Chitin", 1.2f)); break;
                    }
                    break;

                default: // Leather
                    if (body.Zone is HitZone.Chest or HitZone.Abdomen or HitZone.Pelvis)
                        Add($"Jerkin ({name})", front, 180f, 0f, 1, ("Leather", 3f), ("Gambeson", 6f));
                    else if (body.Zone != HitZone.Other)
                        Add($"Leather ({name})", front, 180f, 0f, 1, ("Leather", 2.5f));
                    break;
            }
        }
        return profile;
    }

    /// <summary>Approximate outer surface (m^2) of a collider, for plate weight readouts.</summary>
    public static float SurfaceArea(BoneColliderDefinition c)
    {
        float r = BoneColliderMath.ScaledRadius(c);
        float len = BoneColliderMath.ScaledLength(c);
        Vector3 s = BoneColliderMath.ScaledSize(c);
        return c.Shape switch
        {
            ColliderShapeKind.Sphere => 4f * MathF.PI * r * r,
            ColliderShapeKind.Box => 2f * (s.X * s.Y + s.Y * s.Z + s.X * s.Z),
            ColliderShapeKind.Cylinder => 2f * MathF.PI * r * (r + len),
            _ => 4f * MathF.PI * r * r + 2f * MathF.PI * r * len
        };
    }

    /// <summary>Plate mass (kg): covered share of the collider surface x layer thickness x density.</summary>
    public static float PlateMassKg(ArmorPlateDefinition plate, BoneColliderDefinition? collider, Func<string, LayerMaterialPrototype?> materials)
    {
        if (collider == null) return 0f;
        float coverage = plate.CoverageDegrees >= 179.9f ? 1f : (1f - MathF.Cos(plate.CoverageDegrees * MathF.PI / 180f)) * 0.5f;
        float area = SurfaceArea(collider) * coverage;
        float mass = 0f;
        foreach (var l in plate.Layers)
        {
            var m = l.Material.IsValid ? materials(l.Material.Id!) : null;
            if (m != null) mass += area * (l.ThicknessMm / 1000f) * m.Density;
        }
        return mass;
    }
}
