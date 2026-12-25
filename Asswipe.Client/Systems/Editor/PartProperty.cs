using System.Globalization;
using System.Numerics;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Client.Systems.Editor;

/// <summary>The numbers of a joint that the body part editor's panel shows and changes. Lengths are in centimetres.</summary>
public static class PartProperty
{
    private const float CmPerM = 100f, Percent = 100f;
    private static readonly string[] Axes = ["X", "Y", "Z"];

    /// <summary>A row for a number whose unit is in its name.</summary>
    public static PropertyTable.Row Number(string name, Func<float> get, Action<float> set) =>
        new(name, () => get().ToString("0.####", CultureInfo.InvariantCulture), set);

    /// <summary>How thick the clay is at each of its balls.</summary>
    public static IEnumerable<PropertyTable.Row> OfClay(int balls, Func<int, ClayBall> ball, Action<int, float> set) =>
        Enumerable.Range(0, balls).Select(i => Number($"Thickness: {ball(i).Bone} (cm)", () => ball(i).Radius * 2f * CmPerM, v => set(i, v / (2f * CmPerM))));

    public static IEnumerable<PropertyTable.Row> Of(CreatureJoint joint, CreatureEditorRulesPrototype rules)
    {
        yield return Number("Blend (cm)", () => joint.Blend * CmPerM, v => joint.Blend = Math.Clamp(v / CmPerM, 0f, rules.MostBlend));
        yield return Number("Size (%)", () => joint.Scale * Percent, v => joint.Scale = MathF.Max(rules.LeastPartSize, v / Percent));
        for (int i = 0; i < 3; i++)
        {
            int axis = i;
            yield return Number($"Place {Axes[i]} (cm)", () => joint.Offset[axis] * CmPerM, v =>
            {
                var offset = joint.Offset;
                offset[axis] = v / CmPerM;
                joint.Offset = offset;
            });
        }
    }
}
