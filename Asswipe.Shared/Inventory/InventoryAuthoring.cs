using System.Globalization;
using System.Numerics;
using System.Text;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Items;
using Asswipe.Shared.Prototypes.Inventory;
using Asswipe.Shared.YAML;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Inventory;

/// <summary>
/// Save helpers for the Inventory Editor: <see cref="InventoryPrototype"/> files (<c>Assets/Prototypes/Inventories/</c>),
/// <see cref="ContainerComponent"/> blocks on container entities, and the <c>LoadKit</c> line on a character entity.
/// Component blocks go into the file that defines the entity, leaving the rest of it as it was.
/// </summary>
public static class InventoryAuthoring
{
    public const string Folder = "Inventories";
    public const string ContainerComponentName = "Container";
    public const string LoadComponentName = "LoadKit";

    /// <summary>A flow list with one to four decimals (<c>[0.0, 0.866, -0.2756]</c>), the hand-written file style.</summary>
    public static string Vec(params float[] v) =>
        "[" + string.Join(", ", v.Select(x => (float.IsFinite(x) && MathF.Abs(x) >= 5e-5f ? x : 0f).ToString("0.0###", CultureInfo.InvariantCulture))) + "]";

    public static string Rot(Quaternion q)
    {
        if (MathF.Abs(q.Length() - 1f) > 2e-3f) q = q.LengthSquared() > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;
        return Vec(q.X, q.Y, q.Z, q.W);
    }

    // =========================================================================================================
    // InventoryPrototype
    // =========================================================================================================

    public static string ToYaml(InventoryPrototype inv)
    {
        var sb = new StringBuilder();
        sb.Append("# Authored with the Inventory Editor. Armor: piece entity per armor socket (the sockets are the body's: its\n");
        sb.Append("# ArmorSockets component). Items: container socket, slot, weapon or entity id.\n");
        sb.Append("- type: inventory\n");
        sb.Append("  id: ").Append(inv.ID).Append('\n');
        if (inv.User.IsValid) sb.Append("  user: ").Append(inv.User.Id).Append('\n');
        if (inv.Armor.Count == 0) sb.Append("  armor: []\n");
        else
        {
            sb.Append("  armor:\n");
            foreach (var a in inv.Armor) sb.Append("  - { socket: ").Append(Quote(a.Socket)).Append(", item: ").Append(Quote(a.Item)).Append(" }\n");
        }
        if (inv.Items.Count == 0) sb.Append("  items: []\n");
        else
        {
            sb.Append("  items:\n");
            foreach (var i in inv.Items)
            {
                sb.Append("  - { container: ").Append(Quote(i.Container)).Append(", slot: ").Append(Quote(i.Slot)).Append(", item: ").Append(Quote(i.Item));
                if (i.Count > 0) sb.Append(", count: ").Append(i.Count);
                sb.Append(" }\n");
            }
        }
        return sb.ToString();
    }

    public static string Save(InventoryPrototype inv) => PrototypeFileWriter.Save(Folder, inv.ID, ToYaml(inv));

    public static InventoryPrototype Clone(InventoryPrototype src) => new()
    {
        ID = src.ID,
        User = src.User,
        Armor = src.Armor.Select(a => new InventoryArmorEntry { Socket = a.Socket, Item = a.Item }).ToList(),
        Items = src.Items.Select(i => new InventoryItemEntry { Container = i.Container, Slot = i.Slot, Item = i.Item, Count = i.Count }).ToList()
    };

    // =========================================================================================================
    // Container component
    // =========================================================================================================

    public static List<string> ContainerLines(ContainerComponent c, int indent)
    {
        string pad = new(' ', indent);
        string k = pad + "  ";
        var o = new List<string> { pad + "- type: " + ContainerComponentName };
        if (c.Slots.Count == 0) { o.Add(k + "slots: []"); return o; }
        o.Add(k + "slots:");
        foreach (var s in c.Slots)
        {
            var line = new StringBuilder(k).Append("- { name: ").Append(Quote(s.Name))
                .Append(", position: ").Append(Vec(s.Position.X, s.Position.Y, s.Position.Z))
                .Append(", rotation: ").Append(Rot(s.Rotation));
            if (s.Accepts.Count > 0) line.Append(", accepts: [").Append(string.Join(", ", s.Accepts)).Append(']');
            if (!s.OneHandedOnly) line.Append(", oneHandedOnly: false");
            if (s.MaxSize != ItemSize.Huge) line.Append(", maxSize: ").Append(s.MaxSize);
            if (s.Hand != "hand.R") line.Append(", hand: ").Append(Quote(s.Hand));
            o.Add(line.Append(" }").ToString());
        }
        return o;
    }

    /// <summary>Writes the container block into the entity's file (or a new <c>Inventories/Containers/&lt;id&gt;.yml</c>).</summary>
    public static string SaveContainer(string entityId, ContainerComponent c, out string text) =>
        EntityComponentAuthoring.Save(entityId, ContainerComponentName, indent => ContainerLines(c, indent), Folder + "/Containers",
            () => "- type: entity\n  id: " + entityId + "\n  components:\n" + string.Join("\n", ContainerLines(c, 2)) + "\n", out text);

    public static ContainerComponent Clone(ContainerComponent c) => new()
    {
        Slots = c.Slots.Select(Clone).ToList()
    };

    public static ContainerSlot Clone(ContainerSlot s) => new()
    {
        Name = s.Name,
        Position = s.Position,
        Rotation = s.Rotation,
        Accepts = s.Accepts.ToList(),
        OneHandedOnly = s.OneHandedOnly,
        MaxSize = s.MaxSize,
        Hand = s.Hand
    };

    // =========================================================================================================
    // ArmorSockets on the body entity
    // =========================================================================================================

    public const string SocketsComponentName = "ArmorSockets";

    /// <summary>
    /// The <c>- type: ArmorSockets</c> block, one flow line per socket. Scale is written only when it is not 1, so a body
    /// saved unchanged keeps its file as it was.
    /// </summary>
    public static List<string> SocketsLines(IReadOnlyList<ArmorSocket> sockets, int indent)
    {
        string pad = new(' ', indent);
        string k = pad + "  ";
        var o = new List<string> { pad + "- type: " + SocketsComponentName };
        if (sockets.Count == 0) { o.Add(k + "sockets: []"); return o; }
        o.Add(k + "sockets:");
        foreach (var s in sockets)
        {
            var line = new StringBuilder(k).Append("- { name: ").Append(Quote(s.Name)).Append(", bone: ").Append(Quote(s.Bone))
                .Append(", offset: ").Append(Vec(s.Offset.X, s.Offset.Y, s.Offset.Z)).Append(", rotation: ").Append(Rot(s.Rotation));
            var sc = s.SafeScale;
            if (Vector3.Distance(sc, Vector3.One) > 1e-4f) line.Append(", scale: ").Append(Vec(sc.X, sc.Y, sc.Z));
            o.Add(line.Append(" }").ToString());
        }
        return o;
    }

    /// <summary>Writes the body's sockets into the file that defines <paramref name="entityId"/>.</summary>
    public static string SaveSockets(string entityId, IReadOnlyList<ArmorSocket> sockets, out string text)
    {
        string root = Animation.PoseAuthoring.ResolveSourcePrototypesDirectory();
        if (EntityComponentAuthoring.FindEntityFile(root, entityId) == null)
            throw new InvalidOperationException($"No prototype file defines '{entityId}'.");
        var copy = sockets.Select(s => s.Clone()).ToList();
        return EntityComponentAuthoring.Save(entityId, SocketsComponentName, indent => SocketsLines(copy, indent), Folder, () => string.Empty, out text);
    }

    public static List<ArmorSocket> Clone(IEnumerable<ArmorSocket>? sockets) => sockets?.Select(s => s.Clone()).ToList() ?? new List<ArmorSocket>();

    // =========================================================================================================
    // LoadKit on the character entity
    // =========================================================================================================

    /// <summary>Sets (or with null / empty removes) <c>- type: LoadKit</c> on <paramref name="entityId"/>'s file.</summary>
    public static string SetLoadKit(string entityId, string? inventoryId, out string text)
    {
        Func<int, List<string>>? lines = string.IsNullOrEmpty(inventoryId) ? null
            : indent => new List<string> { new string(' ', indent) + "- type: " + LoadComponentName, new string(' ', indent + 2) + "inventory: " + inventoryId };
        string root = Animation.PoseAuthoring.ResolveSourcePrototypesDirectory();
        if (EntityComponentAuthoring.FindEntityFile(root, entityId) == null)
            throw new InvalidOperationException($"No prototype file defines '{entityId}'.");
        return EntityComponentAuthoring.Save(entityId, LoadComponentName, lines, Folder, () => string.Empty, out text);
    }
}
