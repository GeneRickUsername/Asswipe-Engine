using System.Numerics;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Client.Systems.Editor;

/// <summary>The numbers of a joint that the body part editor's panel shows and changes. Lengths are in centimetres.</summary>
public static class PartProperty
{
    private const float CmPerM = 100f, Percent = 100f;
    private static readonly string[] Axes = ["X", "Y", "Z"];

    public static IEnumerable<CreatureProperty> Of(CreatureJoint joint, CreatureEditorRulesPrototype rules)
    {
        yield return new("Blend (cm)", 1f, () => joint.Blend * CmPerM, v => joint.Blend = Math.Clamp(v / CmPerM, 0f, rules.MostBlend));
        yield return new("Size (%)", rules.PartSizeSnap * Percent, () => joint.Scale * Percent, v => joint.Scale = MathF.Max(rules.LeastPartSize, v / Percent));
        for (int i = 0; i < 3; i++)
        {
            int axis = i;
            yield return new($"Place {Axes[i]} (cm)", rules.PartMoveSnap * CmPerM, () => joint.Offset[axis] * CmPerM, v =>
            {
                var offset = joint.Offset;
                offset[axis] = v / CmPerM;
                joint.Offset = offset;
            });
        }
    }
}
