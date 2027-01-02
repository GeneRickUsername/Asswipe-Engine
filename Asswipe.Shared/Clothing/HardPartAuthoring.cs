using System.Numerics;
using Asswipe.Shared.YAML;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Clothing;

/// <summary>Makes an entity out of a model file, so that other clothes, and everything else, can use it by name.</summary>
public static class HardPartAuthoring
{
    public const string Folder = "Armor/HardParts";

    public static string Text(string id, HardPart part) =>
        $$"""
        # Made in the Clothing Workshop: a model as an entity, for the hard parts of clothes.
        - type: entity
          id: {{id}}
          components:
          - type: Transform
          - type: LoadMesh
            meshPath: {{Quote(part.Mesh)}}
          - type: Material
            slots:
            - { type: {{part.Surface}}, colorA: {{V(part.Color)}}, colorB: {{V(part.Accent)}}, colorC: {{V(Vector3.Min(part.Color * 1.25f, Vector3.One))}} }

        """;

    public static string Save(string id, HardPart part, out string text) => PrototypeFileWriter.Save(Folder, id, text = Text(id, part));
}
