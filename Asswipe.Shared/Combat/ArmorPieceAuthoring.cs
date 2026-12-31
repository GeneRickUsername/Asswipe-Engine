using Asswipe.Shared.Prototypes.Body;
using System.Numerics;
using System.Text;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Combat;

/// <summary>
/// Save helpers for armor pieces (<see cref="ArmorPieceComponent"/> on entity prototypes; Armor Editor > Pieces).
/// <list type="bullet">
/// <item>An entity that already has the component gets its <c>- type: ArmorPiece</c> block regenerated in place.</item>
/// <item>An entity without one (an imported item, a prop) gets the block appended to its components; the rest of its
/// file is left as it was.</item>
/// <item>An id no file defines becomes <c>Armor/Pieces/&lt;id&gt;.yml</c>.</item>
/// </list>
/// </summary>
public static class ArmorPieceAuthoring
{
    public const string ComponentName = "ArmorPiece";
    public const string Folder = "Armor/Pieces";

    /// <summary>The component block (<c>- type: ArmorPiece</c> and its fields) at list indent <paramref name="indent"/>.</summary>
    public static List<string> ComponentLines(in ArmorPieceComponent c, int indent)
    {
        string pad = new(' ', indent);
        string k = pad + "  ";
        var o = new List<string> { pad + "- type: " + ComponentName };
        if (!string.IsNullOrEmpty(c.Name)) o.Add(k + "name: " + Quote(c.Name));
        if (!string.IsNullOrEmpty(c.Socket)) o.Add(k + "socket: " + Quote(c.Socket));
        if (!string.IsNullOrEmpty(c.Bone)) o.Add(k + "bone: " + Quote(c.Bone));
        o.Add(k + "offset: " + Vec(c.Offset.X, c.Offset.Y, c.Offset.Z));
        o.Add(k + "rotation: " + Rot(c.Rotation));
        if (c.Panels.Count == 0) { o.Add(k + "panels: []"); return o; }
        o.Add(k + "panels:");
        foreach (var p in c.Panels)
        {
            o.Add(k + "- name: " + Quote(p.Name));
            string pk = k + "  ";
            o.Add(pk + "position: " + Vec(p.Position.X, p.Position.Y, p.Position.Z));
            o.Add(pk + "rotation: " + Rot(p.Rotation));
            o.Add(pk + "size: " + Vec(p.Size.X, p.Size.Y));
            o.Add(pk + "color: " + Vec(p.Color.X, p.Color.Y, p.Color.Z, p.Color.W));
            if (MathF.Abs(p.AngleDegrees) > 1e-4f) o.Add(pk + "angleDegrees: " + F(p.AngleDegrees));
            if (p.Order != 0) o.Add(pk + "order: " + p.Order);
            if (p.Layers.Count == 0) { o.Add(pk + "layers: []"); continue; }
            o.Add(pk + "layers:");
            foreach (var l in p.Layers)
            {
                o.Add(pk + "- material: " + Quote(l.Material.Id ?? string.Empty));
                o.Add(pk + "  thicknessMm: " + F(l.ThicknessMm));
                if (l.Porosity > 0f) o.Add(pk + "  porosity: " + F(l.Porosity));
                if (l.GapMm2 > 0f) o.Add(pk + "  gapMm2: " + F(l.GapMm2));
            }
        }
        return o;
    }

    private static Quaternion Norm(Quaternion q) => q.LengthSquared() > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;

    /// <summary>A flow list with at least one decimal per value and up to four (<c>[0.0, 0.866, -0.2756]</c>), the style
    /// hand-written prototype files use, so saving an unchanged piece rewrites nothing.</summary>
    private static string Vec(params float[] v) =>
        "[" + string.Join(", ", v.Select(x => (float.IsFinite(x) && MathF.Abs(x) >= 5e-5f ? x : 0f).ToString("0.0###", System.Globalization.CultureInfo.InvariantCulture))) + "]";

    /// <summary>A rotation as written: kept as authored when it is (near) unit length, normalised otherwise.</summary>
    private static string Rot(Quaternion q)
    {
        if (MathF.Abs(q.Length() - 1f) > 2e-3f) q = Norm(q);
        return Vec(q.X, q.Y, q.Z, q.W);
    }

    /// <summary>A whole file holding one entity <paramref name="id"/> with only the piece component.</summary>
    public static string NewFile(string id, in ArmorPieceComponent c)
    {
        var sb = new StringBuilder();
        sb.Append("# Authored with the Armor Editor (Pieces). Panel frame: +X left, +Y up, +Z out of the panel's outer face, metres;\n");
        sb.Append("# the piece frame is its bone's. Layers are outermost first.\n");
        sb.Append("- type: entity\n");
        sb.Append("  id: ").Append(id).Append('\n');
        sb.Append("  components:\n");
        foreach (var line in ComponentLines(c, 2)) sb.Append(line).Append('\n');
        return sb.ToString();
    }

    /// <summary>
    /// <paramref name="text"/> with entity <paramref name="entityId"/>'s ArmorPiece block replaced (or appended), or null
    /// when the entity is not in it.
    /// </summary>
    public static string? Patch(string text, string entityId, ArmorPieceComponent c) =>
        EntityComponentAuthoring.Patch(text, entityId, ComponentName, indent => ComponentLines(c, indent));

    /// <summary>
    /// Writes the piece into the file defining <paramref name="entityId"/> (source tree, and the runtime copy when it is
    /// a different folder), or into a new <c>Armor/Pieces/&lt;id&gt;.yml</c>. Returns the source path and the text written.
    /// </summary>
    public static string Save(string entityId, in ArmorPieceComponent c, out string text)
    {
        var copy = c;
        return EntityComponentAuthoring.Save(entityId, ComponentName, indent => ComponentLines(copy, indent), Folder, () => NewFile(entityId, copy), out text);
    }

    /// <summary>The YAML file under <paramref name="root"/> that defines entity <paramref name="entityId"/>, or null.</summary>
    public static string? FindEntityFile(string root, string entityId) => EntityComponentAuthoring.FindEntityFile(root, entityId);

    /// <summary>Deep copy of a piece's authored fields (runtime state left out).</summary>
    public static ArmorPieceComponent Clone(in ArmorPieceComponent c) => new()
    {
        Name = c.Name,
        Socket = c.Socket,
        Bone = c.Bone,
        Offset = c.Offset,
        Rotation = c.Rotation,
        Panels = c.Panels.Select(Clone).ToList()
    };

    public static ArmorPanelDefinition Clone(ArmorPanelDefinition p) => new()
    {
        Name = p.Name,
        Position = p.Position,
        Rotation = p.Rotation,
        Size = p.Size,
        Color = p.Color,
        AngleDegrees = p.AngleDegrees,
        Order = p.Order,
        CoverageDegrees = p.CoverageDegrees,
        Layers = p.Layers.Select(l => l.Clone()).ToList()
    };

    /// <summary>Panel mass (kg) from its area and layers.</summary>
    public static float PanelMassKg(ArmorPanelDefinition p, Func<string, LayerMaterialPrototype?> materials) =>
        p.Layers.Sum(l => l.Material.IsValid && materials(l.Material.Id!) is { } m ? p.AreaM2 * l.ThicknessMm / 1000f * m.Density : 0f);
}
