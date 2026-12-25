using System.Numerics;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.YAML;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Machines;

/// <summary>Writes a machine's <c>- type: PanelSockets</c> (Collider Editor), and turns a socket into a frame and back.</summary>
public static class PanelSocketAuthoring
{
    public const string ComponentName = "PanelSockets";

    /// <summary>The way a panel in the socket is turned: +Z the way it faces, +Y its top.</summary>
    public static Quaternion RotationOf(in PanelSocket socket)
    {
        var z = socket.Normal.LengthSquared() > 1e-8f ? Vector3.Normalize(socket.Normal) : Vector3.UnitZ;
        var x = Vector3.Cross(socket.Up.LengthSquared() > 1e-8f ? socket.Up : Vector3.UnitY, z);
        x = x.LengthSquared() > 1e-6f ? Vector3.Normalize(x) : Vector3.UnitX;
        var y = Vector3.Cross(z, x);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, z.X, z.Y, z.Z, 0f, 0f, 0f, 0f, 1f)));
    }

    public static PanelSocket At(string name, Vector3 center, Quaternion rotation) => new()
    {
        Name = name,
        Center = center,
        Normal = Vector3.Transform(Vector3.UnitZ, rotation),
        Up = Vector3.Transform(Vector3.UnitY, rotation)
    };

    public static List<string> Lines(IReadOnlyList<PanelSocket> sockets, int indent)
    {
        string pad = new(' ', indent);
        var lines = new List<string> { pad + "- type: " + ComponentName };
        if (sockets.Count == 0) { lines.Add(pad + "  sockets: []"); return lines; }
        lines.Add(pad + "  sockets:");
        foreach (var s in sockets)
            lines.Add($"{pad}  - {{ name: {Quote(s.Name)}, center: {V(s.Center)}, normal: {V(s.Normal)}, up: {V(s.Up)} }}");
        return lines;
    }

    /// <summary>
    /// Writes the sockets into the file that defines the entity. With none left the list is written empty, so that the model's
    /// count again, a parent's written ones included.
    /// </summary>
    public static string Save(string entityId, IReadOnlyList<PanelSocket> sockets, out string text)
    {
        if (EntityComponentAuthoring.FindEntityFile(PoseAuthoring.ResolveSourcePrototypesDirectory(), entityId) == null)
            throw new InvalidOperationException($"No prototype file defines '{entityId}'.");
        var copy = sockets.ToList();
        return EntityComponentAuthoring.Save(entityId, ComponentName, indent => Lines(copy, indent), "Entities", () => string.Empty, out text);
    }
}
