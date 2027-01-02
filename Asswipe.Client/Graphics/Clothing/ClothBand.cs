using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>Makes a strap round each arm, over the sleeve.</summary>
public static class ClothBand
{
    private const int Around = 24;

    public static MeshData Build(ClothBody body, SoftPart part, ClothSurface under)
    {
        var sheet = new ClothSheet(body, part);
        foreach (var arm in new[] { Limb.LeftArm, Limb.RightArm })
        {
            var joints = body.Joints[arm];
            float whole = 0f;
            for (int i = 0; i + 1 < joints.Length; i++) whole += Vector3.Distance(joints[i], joints[i + 1]);
            float left = whole * Math.Clamp(part.ArmAt, 0f, 1f);
            int bone = 0;
            while (bone + 2 < joints.Length && left > Vector3.Distance(joints[bone], joints[bone + 1])) left -= Vector3.Distance(joints[bone], joints[++bone]);
            var along = Vector3.Normalize(joints[bone + 1] - joints[bone]);
            var middle = joints[bone] + along * left;
            var right = Vector3.Normalize(Vector3.Cross(along, Vector3.UnitZ));
            var ahead = Vector3.Cross(right, along);
            var made = new int[Around, 2];
            bool all = true;
            for (int s = 0; s < Around && all; s++)
            {
                float turn = MathF.Tau * s / Around;
                var way = right * MathF.Cos(turn) + ahead * MathF.Sin(turn);
                for (int end = 0; end < 2; end++)
                {
                    var at = middle + along * part.Width * (end - 0.5f);
                    if (!under.Cast(at + way * 0.3f, -way, 0.3f, arm, out var on, out float free)) { all = false; break; }
                    made[s, end] = sheet.Add(on.At + way * (part.Loose + part.Thickness), on, free);
                }
            }
            if (all)
                for (int s = 0; s < Around; s++)
                {
                    int next = (s + 1) % Around;
                    sheet.Quad(made[s, 0], made[next, 0], made[next, 1], made[s, 1]);
                }
            if (all && sheet.Triangles.Count > 0)
            {
                var (a, b, c) = sheet.Triangles[0];
                if (Vector3.Dot(Vector3.Cross(sheet.At[b] - sheet.At[a], sheet.At[c] - sheet.At[a]), sheet.At[a] - middle) < 0f)
                    for (int i = 0; i < sheet.Triangles.Count; i++) sheet.Triangles[i] = (sheet.Triangles[i].A, sheet.Triangles[i].C, sheet.Triangles[i].B);
            }
            else sheet.Triangles.Clear();
            sheet.Close(inside: false, _ => part.Loose + part.Thickness + 0.001f);
        }
        return sheet.Done();
    }
}
