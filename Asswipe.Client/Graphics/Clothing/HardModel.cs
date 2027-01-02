using System.Numerics;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>What a hard part looks like and is made of, by its entity or its own numbers.</summary>
/// <param name="Mesh">A model file. Empty if there is none.</param>
/// <param name="Panels">The flat plates that an entity brings. Without any, the model itself stops hits.</param>
public sealed record HardModel(string Mesh, Vector3 MeshOffset, List<MaterialSlot>? Slots, List<ArmorPanelDefinition> Panels)
{
    public static HardModel Of(HardPart part, PrototypeManager protos)
    {
        var paint = new List<MaterialSlot> { Paint(part.Surface, part.Color, part.Accent, 0f) };
        if (part.Entity.Length == 0) return new HardModel(part.Mesh, Vector3.Zero, paint, []);
        var load = Component<LoadMeshComponent>(part.Entity, "LoadMesh", protos);
        var look = Component<MaterialComponent>(part.Entity, "Material", protos);
        var piece = Component<ArmorPieceComponent>(part.Entity, "ArmorPiece", protos);
        return new HardModel(load?.MeshPath ?? string.Empty, load?.Offset ?? Vector3.Zero, part.Painted || look?.Slots is not { Count: > 0 } ? paint : look.Value.Slots, piece?.Panels ?? []);
    }

    public static MaterialSlot Paint(SurfaceMaterial surface, Vector3 color, Vector3 accent, float dirt) =>
        new(surface, color, accent, surface == SurfaceMaterial.Mail ? new Vector3(0.22f, 0.11f, 0.06f) : Vector3.Min(color * 1.25f, Vector3.One), dirt: dirt);

    public static T? Component<T>(string entity, string name, PrototypeManager protos) where T : struct
    {
        var found = protos.TryGetEntityPrototype(entity)?.Components.FirstOrDefault(c => string.Equals(c.Key, name, StringComparison.OrdinalIgnoreCase));
        return found is { Key: { } key, Value: { } fields } && protos.TryCreateComponent(key, fields, entity, out object? made) && made is T component ? component : null;
    }
}
