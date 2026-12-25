using Asswipe.Shared.Models;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Editor;

/// <summary>A choice of which entity prototypes a picker lists.</summary>
public sealed record MeshEntityFilter(string Name, Func<EntityPrototype, bool> Fits)
{
    public static readonly IReadOnlyList<MeshEntityFilter> All = new MeshEntityFilter[]
    {
        new("All entities", _ => true),
        new("Static models", p => !IsSkeletal(p)),
        new("Skeletal models", IsSkeletal),
        new("With colliders", HasColliders),
        new("Without colliders", p => !HasColliders(p)),
        new("With sockets", p => Has(p, "PanelSockets") || Has(p, "ArmorSockets")),
        new("Machines", p => Has(p, "Machine")),
        new("Items", p => Has(p, "Item")),
        new("Weapons", p => Has(p, "WeaponItem")),
        new("Armor", p => Has(p, "ArmorPiece")),
        new("Body parts", p => Has(p, "BodyPart"))
    };

    /// <summary>Whether it has a skeleton: its model has bones, or it has a ragdoll.</summary>
    public static bool IsSkeletal(EntityPrototype p) =>
        Has(p, "Ragdoll") || Field(p, "LoadMesh", "meshPath") is { } path && ModelFile.HasSkeleton(path);

    private static bool HasColliders(EntityPrototype p) => Has(p, "Ragdoll") || Has(p, "ColliderSet");

    private static bool Has(EntityPrototype p, string component) => p.Components.Keys.Any(k => string.Equals(k, component, StringComparison.OrdinalIgnoreCase));

    private static string? Field(EntityPrototype p, string component, string field) => p.Components
        .Where(c => string.Equals(c.Key, component, StringComparison.OrdinalIgnoreCase)).SelectMany(c => c.Value)
        .Where(f => string.Equals(f.Key, field, StringComparison.OrdinalIgnoreCase)).Select(f => f.Value?.ToString()).FirstOrDefault();
}
