using System.Globalization;
using System.Numerics;
using System.Text;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Combat;

/// <summary>
/// KSP-style modular armor harness authoring: shape templates, bone/transform symmetry mirroring, and YAML save helpers.
/// </summary>
public static class ArmorHarnessAuthoring
{
    public const string Folder = "Armor/Harnesses";

    /// <summary>Built-in stampable shapes for the KSP Armor Builder palette.</summary>
    public static readonly IReadOnlyList<string> ShapeTemplates = new[]
    {
        "FlatPlate",
        "ChestPlate",
        "Pauldron",
        "LimbGuard",
        "Gorget",
        "HelmetPlate",
        "Pouch",
        "ShieldNode"
    };

    /// <summary>Creates a fresh <see cref="ArmorHarnessPart"/> from a palette shape name.</summary>
    public static ArmorHarnessPart CreateShapeTemplate(string shape, string bone, Vector3 offset, Quaternion rotation, string defaultMaterial = "HardenedSteel")
    {
        var part = new ArmorHarnessPart
        {
            Name = shape,
            Shape = shape,
            Bone = bone,
            Offset = offset,
            Rotation = rotation,
            Scale = Vector3.One
        };

        var steel = new Vector4(0.36f, 0.44f, 0.56f, 1f);
        var darkSteel = new Vector4(0.45f, 0.20f, 0.20f, 1f);
        var pouchBrown = new Vector4(0.38f, 0.32f, 0.24f, 1f);
        var shieldViolet = new Vector4(0.64f, 0.28f, 0.92f, 1f);

        ArmorPanelDefinition MakePanel(string name, Vector3 pos, Quaternion rot, Vector2 size, string mat, float mm, Vector4 color) => new()
        {
            Name = name,
            Position = pos,
            Rotation = rot,
            Size = size,
            Color = color,
            Order = 1,
            CoverageDegrees = 180f,
            Layers = { new ArmorLayerDefinition { Material = mat, ThicknessMm = mm } }
        };

        switch (shape)
        {
            case "ChestPlate":
                // Sloped 3-panel breastplate (centre + angled left/right ribs)
                part.Panels.Add(MakePanel("Center", new Vector3(0f, 0f, 0.01f), Quaternion.Identity, new Vector2(0.22f, 0.28f), defaultMaterial, 6f, steel));
                part.Panels.Add(MakePanel("LeftWing", new Vector3(0.125f, 0f, -0.025f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.45f), new Vector2(0.09f, 0.24f), defaultMaterial, 5f, steel));
                part.Panels.Add(MakePanel("RightWing", new Vector3(-0.125f, 0f, -0.025f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, -0.45f), new Vector2(0.09f, 0.24f), defaultMaterial, 5f, steel));
                break;

            case "Pauldron":
                // Angled two-plate shoulder cap
                part.Panels.Add(MakePanel("UpperCap", new Vector3(0f, 0.045f, 0.01f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.35f), new Vector2(0.16f, 0.11f), defaultMaterial, 5f, darkSteel));
                part.Panels.Add(MakePanel("LowerGuard", new Vector3(0f, -0.045f, 0.015f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.15f), new Vector2(0.15f, 0.11f), defaultMaterial, 4.5f, darkSteel));
                break;

            case "LimbGuard":
                // Forearm / shin curved 3-strip wrap
                part.Panels.Add(MakePanel("Front", new Vector3(0f, 0f, 0.01f), Quaternion.Identity, new Vector2(0.09f, 0.24f), defaultMaterial, 4f, steel));
                part.Panels.Add(MakePanel("SideL", new Vector3(0.055f, 0f, -0.015f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.65f), new Vector2(0.05f, 0.22f), defaultMaterial, 3.5f, steel));
                part.Panels.Add(MakePanel("SideR", new Vector3(-0.055f, 0f, -0.015f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, -0.65f), new Vector2(0.05f, 0.22f), defaultMaterial, 3.5f, steel));
                break;

            case "Gorget":
                part.Panels.Add(MakePanel("Collar", new Vector3(0f, 0f, 0.01f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.25f), new Vector2(0.22f, 0.09f), defaultMaterial, 5f, darkSteel));
                break;

            case "HelmetPlate":
                part.Panels.Add(MakePanel("Brow", new Vector3(0f, 0f, 0.01f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.2f), new Vector2(0.18f, 0.12f), defaultMaterial, 6f, steel));
                break;

            case "Pouch":
                part.Panels.Add(MakePanel("Pouch", new Vector3(0f, 0f, 0.025f), Quaternion.Identity, new Vector2(0.10f, 0.14f), "Leather", 12f, pouchBrown));
                break;

            case "ShieldNode":
                part.Panels.Add(MakePanel("Emitter", new Vector3(0f, 0f, 0.012f), Quaternion.Identity, new Vector2(0.09f, 0.09f), defaultMaterial, 3f, shieldViolet));
                break;

            default:
                part.Panels.Add(MakePanel("Plate", new Vector3(0f, 0f, 0.008f), Quaternion.Identity, new Vector2(0.16f, 0.16f), defaultMaterial, 4f, steel));
                break;
        }

        return part;
    }

    /// <summary>
    /// Returns the left/right counterpart bone name (e.g. <c>UpperArm.L</c> &lt;-&gt; <c>UpperArm.R</c>,
    /// <c>arm_l</c> &lt;-&gt; <c>arm_r</c>, <c>LeftArm</c> &lt;-&gt; <c>RightArm</c>), or the same bone if it is central (e.g. <c>chest</c>).
    /// </summary>
    public static string MirrorBoneName(string bone)
    {
        if (string.IsNullOrEmpty(bone)) return bone;
        if (bone.EndsWith(".L", StringComparison.Ordinal)) return bone[..^2] + ".R";
        if (bone.EndsWith(".R", StringComparison.Ordinal)) return bone[..^2] + ".L";
        if (bone.EndsWith("_L", StringComparison.Ordinal)) return bone[..^2] + "_R";
        if (bone.EndsWith("_R", StringComparison.Ordinal)) return bone[..^2] + "_L";
        if (bone.EndsWith("_l", StringComparison.Ordinal)) return bone[..^2] + "_r";
        if (bone.EndsWith("_r", StringComparison.Ordinal)) return bone[..^2] + "_l";
        if (bone.Contains("Left", StringComparison.Ordinal)) return bone.Replace("Left", "Right", StringComparison.Ordinal);
        if (bone.Contains("Right", StringComparison.Ordinal)) return bone.Replace("Right", "Left", StringComparison.Ordinal);
        if (bone.Contains("left", StringComparison.Ordinal)) return bone.Replace("left", "right", StringComparison.Ordinal);
        if (bone.Contains("right", StringComparison.Ordinal)) return bone.Replace("right", "left", StringComparison.Ordinal);
        return bone;
    }

    /// <summary>
    /// Mirrors a world position and orientation across the character rig's sagittal (X = 0) plane.
    /// Produces a valid right-handed rotation so mirrored plates face outward symmetrically.
    /// </summary>
    public static void MirrorPoseAcrossRigX(
        Vector3 rigOrigin,
        Quaternion rigRotation,
        Vector3 worldPos,
        Quaternion worldRot,
        out Vector3 mirroredWorldPos,
        out Quaternion mirroredWorldRot)
    {
        var invRig = Quaternion.Inverse(rigRotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(rigRotation) : Quaternion.Identity);

        Vector3 localPos = Vector3.Transform(worldPos - rigOrigin, invRig);
        localPos.X = -localPos.X;
        mirroredWorldPos = rigOrigin + Vector3.Transform(localPos, rigRotation);

        Quaternion localRot = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Normalize(worldRot), invRig));
        // Reflect forward (+Z) and up (+Y) across YZ plane (X -> -X), then rebuild right-handed basis (+X = cross(+Y, +Z)).
        Vector3 fwd = Vector3.Transform(Vector3.UnitZ, localRot);
        Vector3 up = Vector3.Transform(Vector3.UnitY, localRot);
        fwd.X = -fwd.X;
        up.X = -up.X;
        fwd = fwd.LengthSquared() > 1e-8f ? Vector3.Normalize(fwd) : Vector3.UnitZ;
        Vector3 right = Vector3.Cross(up, fwd);
        if (right.LengthSquared() < 1e-8f) right = Vector3.UnitX;
        else right = Vector3.Normalize(right);
        up = Vector3.Normalize(Vector3.Cross(fwd, right));

        var m = new Matrix4x4(
            right.X, right.Y, right.Z, 0f,
            up.X, up.Y, up.Z, 0f,
            fwd.X, fwd.Y, fwd.Z, 0f,
            0f, 0f, 0f, 1f);
        Quaternion mirroredLocal = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
        mirroredWorldRot = Quaternion.Normalize(Quaternion.Concatenate(mirroredLocal, rigRotation));
    }

    public static ArmorHarnessPrototype Clone(ArmorHarnessPrototype src) => new()
    {
        ID = src.ID,
        Name = src.Name,
        Skeleton = src.Skeleton,
        Parts = src.Parts.Select(ClonePart).ToList()
    };

    public static ArmorHarnessPart ClonePart(ArmorHarnessPart p) => new()
    {
        Name = p.Name,
        PieceId = p.PieceId,
        Shape = p.Shape,
        Bone = p.Bone,
        Offset = p.Offset,
        Rotation = p.Rotation,
        Scale = p.Scale,
        SymmetryGroup = p.SymmetryGroup,
        Panels = p.Panels.Select(ArmorPieceAuthoring.Clone).ToList()
    };

    public static string Serialize(ArmorHarnessPrototype harness)
    {
        var sb = new StringBuilder();
        sb.Append("# Authored with the KSP-style Armor Harness Builder (ArmorEditor > Harness).\n");
        sb.Append("- type: armorHarness\n");
        sb.Append("  id: ").Append(harness.ID).Append('\n');
        if (!string.IsNullOrEmpty(harness.Name)) sb.Append("  name: ").Append(Quote(harness.Name)).Append('\n');
        if (harness.Skeleton.IsValid) sb.Append("  skeleton: ").Append(Quote(harness.Skeleton.Id!)).Append('\n');
        if (harness.Parts.Count == 0) { sb.Append("  parts: []\n"); return sb.ToString(); }
        sb.Append("  parts:\n");
        foreach (var p in harness.Parts)
        {
            sb.Append("  - name: ").Append(Quote(p.Name)).Append('\n');
            if (!string.IsNullOrEmpty(p.PieceId)) sb.Append("    pieceId: ").Append(Quote(p.PieceId)).Append('\n');
            if (!string.IsNullOrEmpty(p.Shape)) sb.Append("    shape: ").Append(Quote(p.Shape)).Append('\n');
            sb.Append("    bone: ").Append(Quote(p.Bone)).Append('\n');
            sb.Append("    offset: ").Append(Vec(p.Offset.X, p.Offset.Y, p.Offset.Z)).Append('\n');
            var q = p.SafeRotation;
            sb.Append("    rotation: ").Append(Vec(q.X, q.Y, q.Z, q.W)).Append('\n');
            if (Vector3.Distance(p.Scale, Vector3.One) > 1e-4f)
                sb.Append("    scale: ").Append(Vec(p.Scale.X, p.Scale.Y, p.Scale.Z)).Append('\n');
            if (p.SymmetryGroup > 0) sb.Append("    symmetryGroup: ").Append(p.SymmetryGroup).Append('\n');
            if (p.Panels.Count > 0)
            {
                sb.Append("    panels:\n");
                foreach (var pn in p.Panels)
                {
                    sb.Append("    - name: ").Append(Quote(pn.Name)).Append('\n');
                    sb.Append("      position: ").Append(Vec(pn.Position.X, pn.Position.Y, pn.Position.Z)).Append('\n');
                    var pq = pn.SafeRotation;
                    sb.Append("      rotation: ").Append(Vec(pq.X, pq.Y, pq.Z, pq.W)).Append('\n');
                    sb.Append("      size: ").Append(Vec(pn.Size.X, pn.Size.Y)).Append('\n');
                    sb.Append("      color: ").Append(Vec(pn.Color.X, pn.Color.Y, pn.Color.Z, pn.Color.W)).Append('\n');
                    if (pn.Order != 0) sb.Append("      order: ").Append(pn.Order).Append('\n');
                    sb.Append("      layers:\n");
                    foreach (var l in pn.Layers)
                    {
                        sb.Append("      - material: ").Append(Quote(l.Material.Id ?? string.Empty)).Append('\n');
                        sb.Append("        thicknessMm: ").Append(F(l.ThicknessMm)).Append('\n');
                    }
                }
            }
        }
        return sb.ToString();
    }

    public static string Save(ArmorHarnessPrototype harness) =>
        PrototypeFileWriter.Save(Folder, harness.ID, Serialize(harness));

    private static string Vec(params float[] v) =>
        "[" + string.Join(", ", v.Select(x => (float.IsFinite(x) && MathF.Abs(x) >= 5e-5f ? x : 0f).ToString("0.0###", CultureInfo.InvariantCulture))) + "]";
}
