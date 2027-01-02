using System.Globalization;
using System.Numerics;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.YAML;
using static Asswipe.Client.Systems.UI.PropertyTable;

namespace Asswipe.Client.Systems.Editor;

/// <summary>The numbers of a piece of clothing and its parts as rows. A star marks what is not as in the parent.</summary>
public sealed class ClothingRows(PrototypeManager protos)
{
    private const string Nothing = "(none)";

    private static string Number(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    public IEnumerable<Row> OfAll(ClothingDraft draft, IReadOnlyList<string> sockets, Func<string, string> boneOf)
    {
        yield return new Row("Name in the game", () => draft.Piece.Name, SetText: t => { draft.Piece.Name = t; return true; });
        yield return Row.Of("Worn at", () => draft.Piece.Socket, () => sockets, s => (draft.Piece.Socket, draft.Piece.Bone) = (s, boneOf(s)));
        yield return new Row("Layer (higher is over)", () => draft.Clothing.Layer.ToString(), SetNumber: v => draft.Clothing.Layer = Math.Clamp((int)MathF.Round(v), 0, 12));
        yield return new Row("Variant of", () => draft.Parent.Length > 0 ? draft.Parent : Nothing);
    }

    public IEnumerable<Row> Of(SoftPart part, SoftPart? above)
    {
        string Star(string name, bool same) => above == null || same ? name : name + " *";
        yield return Row.Of(Star("Kind", part.Kind == above?.Kind), () => part.Kind, v => part.Kind = v);
        yield return Row.Of(Star("Looks like", part.Surface == above?.Surface), () => part.Surface, v => part.Surface = v);
        yield return Tint(Star("Color", part.Color == above?.Color), () => part.Color, v => part.Color = v);
        yield return Tint(Star("Second color", part.Accent == above?.Accent), () => part.Accent, v => part.Accent = v);
        yield return Protection(Star("Protects as", part.Material == above?.Material), () => part.Material, v => part.Material = v);
        foreach (var row in Dials(part, above, part.Kind)) yield return row;
    }

    public IEnumerable<Row> Of(HardPart part, HardPart? above, IReadOnlyList<string> bones, Action<string> moveTo)
    {
        string Star(string name, bool same) => above == null || same ? name : name + " *";
        yield return new Row("From", () => part.Entity.Length > 0 ? part.Entity : Path.GetFileName(part.Mesh));
        yield return Row.Of(Star("On the bone", part.Bone == above?.Bone), () => part.Bone, () => bones, moveTo);
        yield return Row.Flag(Star("On both sides", part.Mirror == above?.Mirror), () => part.Mirror, v => part.Mirror = v);
        for (int i = 0; i < 3; i++)
        {
            int axis = i;
            yield return new Row(Star("Size " + "XYZ"[i], part.Scale[i] == above?.Scale[i]), () => Number(part.Scale[axis]), SetNumber: v => part.Scale[axis] = Math.Clamp(v, 0.001f, 100f));
        }
        if (part.Entity.Length > 0) yield return Row.Flag(Star("Painted over", part.Painted == above?.Painted), () => part.Painted, v => part.Painted = v);
        if (part.Entity.Length == 0 || part.Painted)
        {
            yield return Row.Of(Star("Looks like", part.Surface == above?.Surface), () => part.Surface, v => part.Surface = v);
            yield return Tint(Star("Color", part.Color == above?.Color), () => part.Color, v => part.Color = v);
            yield return Tint(Star("Second color", part.Accent == above?.Accent), () => part.Accent, v => part.Accent = v);
        }
        yield return Protection(Star("Protects as", part.Material == above?.Material), () => part.Material, v => part.Material = v);
        foreach (var row in Dials(part, above, null)) yield return row;
    }

    private Row Protection(string name, Func<string> get, Action<string> set)
    {
        var all = protos.EnumeratePrototypes<LayerMaterialPrototype>().Select(m => m.ID).Order(StringComparer.OrdinalIgnoreCase).Prepend(Nothing).ToList();
        return Row.Of(name, () => get().Length > 0 ? get() : Nothing, () => all, v => set(v == Nothing ? string.Empty : v));
    }

    private static IEnumerable<Row> Dials<T>(T part, T? above, SoftKind? kind) where T : class
    {
        foreach (var (field, dial) in DialAttribute.Of(typeof(T)))
        {
            if (kind is { } k && !dial.For(k)) continue;
            bool same = above == null || Equals(field.GetValue(part), field.GetValue(above));
            float Get() => (float)field.GetValue(part)!;
            yield return new Row(same ? dial.Name : dial.Name + " *",
                () => dial.Plain ? Number(Get()) : dial.Share ? Number(Get() * 100f) + " %" : Number(Get() * 100f) + " cm",
                SetNumber: v => field.SetValue(part, Math.Clamp(dial.Share ? v / 100f : v, dial.Min, dial.Max)));
        }
    }

    /// <summary>A color is typed as three numbers from 0 to 255 or as #rrggbb, as it is seen on the screen.</summary>
    private static Row Tint(string name, Func<Vector3> get, Action<Vector3> set) => new(name, () => Hex(get()), SetText: text =>
    {
        if (!TryColor(text, out var color)) return false;
        set(color);
        return true;
    });

    public static string Hex(Vector3 color)
    {
        int Seen(float v) => (int)MathF.Round(MathF.Pow(Math.Clamp(v, 0f, 1f), 1f / 2.2f) * 255f);
        return $"#{Seen(color.X):x2}{Seen(color.Y):x2}{Seen(color.Z):x2}";
    }

    public static bool TryColor(string text, out Vector3 color)
    {
        color = default;
        text = text.Trim();
        int[] seen;
        if (text.TrimStart('#') is { Length: 6 } hex && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int all)) seen = [all >> 16, all >> 8 & 255, all & 255];
        else
        {
            var words = text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            if (words.Length != 3 || !words.All(w => int.TryParse(w, out _))) return false;
            seen = words.Select(int.Parse).ToArray();
        }
        float Light(int v) => MathF.Pow(Math.Clamp(v, 0, 255) / 255f, 2.2f);
        color = new Vector3(Light(seen[0]), Light(seen[1]), Light(seen[2]));
        return true;
    }
}
