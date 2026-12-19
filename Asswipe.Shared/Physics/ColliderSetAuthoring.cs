using System.Text;
using Asswipe.Shared.Prototypes.Physics;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Physics;

/// <summary>Serialization for <see cref="ColliderSetPrototype"/> (Collider Editor). Files go to <c>Assets/Prototypes/ColliderSets/&lt;id&gt;.yml</c>.</summary>
public static class ColliderSetAuthoring
{
    public const string Folder = "ColliderSets";

    public static string ToYaml(ColliderSetPrototype set)
    {
        var sb = new StringBuilder();
        sb.Append("# Authored with the Collider Editor. Offsets/sizes are metres in the entity's frame.\n");
        sb.Append("- type: colliderSet\n");
        sb.Append("  id: ").Append(Quote(set.ID)).Append('\n');
        if (set.Entity.IsValid) sb.Append("  entity: ").Append(Quote(set.Entity.Id!)).Append('\n');
        sb.Append("  mass: ").Append(F(set.Mass)).Append('\n');
        sb.Append("  friction: ").Append(F(set.Friction)).Append('\n');
        if (set.Colliders.Count == 0) { sb.Append("  colliders: []\n"); return sb.ToString(); }

        sb.Append("  colliders:\n");
        foreach (var b in set.Colliders)
        {
            sb.Append("  - shape: ").Append(b.Shape).Append('\n');
            if (b.Shape == ColliderShapeKind.Box)
                sb.Append("    size: ").Append(V(b.Size)).Append('\n');
            else
            {
                sb.Append("    radius: ").Append(F(b.Radius)).Append('\n');
                if (b.Shape != ColliderShapeKind.Sphere) sb.Append("    length: ").Append(F(b.Length)).Append('\n');
            }
            sb.Append("    offset: ").Append(V(b.Offset)).Append('\n');
            sb.Append("    rotation: ").Append(Q(b.Rotation)).Append('\n');
            if (b.Scale != System.Numerics.Vector3.One) sb.Append("    scale: ").Append(V(b.Scale)).Append('\n');
            sb.Append("    massFraction: ").Append(F(b.MassFraction)).Append('\n');
        }
        return sb.ToString();
    }

    public static string Save(ColliderSetPrototype set) => Asswipe.Shared.YAML.PrototypeFileWriter.Save(Folder, set.ID, ToYaml(set));

    public static ColliderSetPrototype Clone(ColliderSetPrototype src) => new()
    {
        ID = src.ID,
        Entity = src.Entity,
        Mass = src.Mass,
        Friction = src.Friction,
        Colliders = src.Colliders.Select(RagdollAuthoring.Clone).ToList()
    };

    /// <summary>The set a plain single shape (the old one-collider-per-entity data) turns into: that shape at the entity origin.</summary>
    public static ColliderSetPrototype FromSingle(string id, BoneColliderDefinition shape, float mass = 10f) =>
        new() { ID = id, Mass = mass, Colliders = new() { RagdollAuthoring.Clone(shape) } };

    public const string ComponentName = "ColliderSet";

    /// <summary>Points entity <paramref name="entityId"/>'s prototype file at <paramref name="setId"/> (<c>- type: ColliderSet</c>); null/empty removes the block.</summary>
    public static string SetOnEntity(string entityId, string? setId, out string text)
    {
        Func<int, List<string>>? lines = string.IsNullOrEmpty(setId) ? null
            : indent => new List<string> { new string(' ', indent) + "- type: " + ComponentName, new string(' ', indent + 2) + "set: " + setId };
        string root = Asswipe.Shared.Animation.PoseAuthoring.ResolveSourcePrototypesDirectory();
        if (Asswipe.Shared.YAML.EntityComponentAuthoring.FindEntityFile(root, entityId) == null)
            throw new InvalidOperationException($"No prototype file defines '{entityId}'.");
        return Asswipe.Shared.YAML.EntityComponentAuthoring.Save(entityId, ComponentName, lines, Folder, () => string.Empty, out text);
    }
}
