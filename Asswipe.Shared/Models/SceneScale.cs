using Silk.NET.Assimp;

namespace Asswipe.Shared.Models;

/// <summary>How long an imported scene's unit is.</summary>
public static class SceneScale
{
    /// <summary>Metres per scene unit, from the FBX <c>UnitScaleFactor</c> metadata (centimetres per unit); 1 when absent.</summary>
    public static unsafe float MetresPerUnit(Scene* scene)
    {
        if (scene == null || scene->MMetaData == null) return 1f;

        Metadata* meta = scene->MMetaData;
        for (uint i = 0; i < meta->MNumProperties; i++)
        {
            if (meta->MKeys[i].AsString != "UnitScaleFactor") continue;

            MetadataEntry entry = meta->MValues[i];
            double cmPerUnit = entry.MType switch
            {
                MetadataType.Float => *(float*)entry.MData,
                MetadataType.Double => *(double*)entry.MData,
                MetadataType.Int32 => *(int*)entry.MData,
                _ => double.NaN
            };

            return double.IsFinite(cmPerUnit) && cmPerUnit > 0 ? (float)(cmPerUnit / 100.0) : 1f;
        }

        return 1f;
    }
}
