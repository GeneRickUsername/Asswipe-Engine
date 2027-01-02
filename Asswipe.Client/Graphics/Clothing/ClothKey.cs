using System.Globalization;
using System.Text;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>Names the shape of a soft part. Two with the same name have the same mesh, whatever color they are.</summary>
public static class ClothKey
{
    private static readonly System.Reflection.FieldInfo[] Shape = DialAttribute.Of(typeof(SoftPart)).Select(d => d.Field)
        .Where(f => f.Name is not (nameof(SoftPart.Dirt) or nameof(SoftPart.ThicknessMm))).ToArray();

    public static string Of(SoftPart part, int layer)
    {
        var name = new StringBuilder().Append(part.Kind).Append(layer);
        foreach (var field in Shape) name.Append(':').Append(((float)field.GetValue(part)!).ToString("0.#####", CultureInfo.InvariantCulture));
        return name.ToString();
    }
}
