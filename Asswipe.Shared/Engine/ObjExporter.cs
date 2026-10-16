using System.Globalization;
using System.Text;

using Asswipe.Shared.Graphics.Buffers;

namespace Asswipe.Shared.Engine;

public static class ObjExporter
{
    public static void SaveToObj(
        List<TextCurveVertex> vertices,
        List<uint> indices,
        string filePath)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# TextCurveVertex OBJ Export");

        // Write positions and UVs
        foreach (var v in vertices)
        {
            // Note: In 2D, Z is 0.0f
            sb.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                "v {0:F6} {1:F6} 0.000000",
                v.Position.X, v.Position.Y));

            sb.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                "vt {0:F6} {1:F6}",
                v.UV.X, v.UV.Y));
        }

        // Write triangle faces (OBJ format uses 1-based indexing)
        for (int i = 0; i < indices.Count; i += 3)
        {
            uint i0 = indices[i] + 1;
            uint i1 = indices[i + 1] + 1;
            uint i2 = indices[i + 2] + 1;

            sb.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                "f {0}/{0} {1}/{1} {2}/{2}",
                i0, i1, i2));
        }

        File.WriteAllText(filePath, sb.ToString());
    }
}
