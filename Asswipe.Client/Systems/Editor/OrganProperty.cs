using System.Numerics;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;

namespace Asswipe.Client.Systems.Editor;

/// <summary>The numbers of an organ that the Creature Editor's panel shows and changes.</summary>
public static class OrganProperty
{
    private const float CmPerM = 100f, MlPerLitre = 1000f;
    private static readonly string[] Axes = ["X", "Y", "Z"];

    /// <summary>Lengths are in centimetres, and a size is all the way across.</summary>
    public static IEnumerable<PropertyTable.Row> Of(OrganDefinition organ, CreatureEditorRulesPrototype rules)
    {
        yield return PartProperty.Number("Size, all (% of now)", () => 100f, v => organ.HalfExtents = Vector3.Max(organ.HalfExtents * MathF.Max(0f, v / 100f), new Vector3(OrganShape.Least)));
        for (int i = 0; i < 3; i++)
        {
            int axis = i;
            yield return PartProperty.Number($"Size {Axes[i]} (cm)", () => organ.HalfExtents[axis] * 2f * CmPerM,
                v => organ.HalfExtents = With(organ.HalfExtents, axis, MathF.Max(OrganShape.Least, v / (2f * CmPerM))));
        }
        for (int i = 0; i < 3; i++)
        {
            int axis = i;
            yield return PartProperty.Number($"Place {Axes[i]} (cm)", () => organ.Offset[axis] * CmPerM, v => organ.Offset = With(organ.Offset, axis, v / CmPerM));
        }
        yield return PartProperty.Number("Health", () => organ.MaxHealth, v => organ.MaxHealth = MathF.Max(1f, v));
        yield return PartProperty.Number("Pain", () => organ.Pain, v => organ.Pain = MathF.Max(0f, v));
        yield return PartProperty.Number("Bleeding (ml/s)", () => organ.Bleed * MlPerLitre, v => organ.Bleed = MathF.Max(0f, v / MlPerLitre));
    }

    private static Vector3 With(Vector3 v, int axis, float value)
    {
        v[axis] = value;
        return v;
    }
}
