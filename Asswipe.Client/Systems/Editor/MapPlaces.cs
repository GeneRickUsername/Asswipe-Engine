using System.Globalization;
using System.Text.RegularExpressions;

namespace Asswipe.Client.Systems.Editor;

/// <summary>The Map Editor's list of everywhere one can go: planets, what stands on them, and any latitude and longitude typed in.</summary>
public sealed partial class MapPlaces(MapEditorSystem editor)
{
    /// <summary>What is typed when nothing in the list fits.</summary>
    public const string Hint = "no such place. For a spot, type latitude, longitude";

    /// <summary>Either a body (or the whole system, when empty), or an object of the map by its uid.</summary>
    private readonly record struct Entry(string Name, string? Body, int Uid);

    private readonly List<Entry> _listed = new();

    public IReadOnlyList<string> List()
    {
        _listed.Clear();
        foreach (var (uid, name) in editor.PlacesOnMap()) _listed.Add(new(name, null, uid));
        var bodies = editor.Bodies.AllBodies().ToList();
        if (bodies.Count > 0) _listed.Add(new("The solar system", string.Empty, 0));
        foreach (string body in bodies) _listed.Add(new($"{body} (all of it)", body, 0));
        return _listed.Select(e => e.Name).ToList();
    }

    public void Pick(int index)
    {
        if (index < 0 || index >= _listed.Count) return;
        var entry = _listed[index];
        if (entry.Body == null)
        {
            editor.Select(entry.Uid);
            editor.Handle("map:focus");
        }
        else if (entry.Body.Length == 0) editor.Handle("map:view-system");
        else
        {
            editor.SelectBody(entry.Body);
            editor.Handle("map:focus");
        }
    }

    public void Typed(string text)
    {
        if (TryCoordinates(text, out double latitude, out double longitude)) editor.GoTo(latitude, longitude);
        else editor.Say($"There is no place '{text.Trim()}'. Type part of a name, or a latitude and longitude such as -39.07, -87.62.");
    }

    /// <summary>Reads "-39.07, -87.62" (or with a space between them).</summary>
    public static bool TryCoordinates(string text, out double latitude, out double longitude)
    {
        (latitude, longitude) = (0.0, 0.0);
        var match = Two().Match(text);
        return match.Success
            && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out latitude)
            && double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out longitude)
            && Math.Abs(latitude) <= 90.0 && Math.Abs(longitude) <= 360.0;
    }

    [GeneratedRegex(@"^\s*([-+]?\d+(?:\.\d+)?)\s*[,;\s]\s*([-+]?\d+(?:\.\d+)?)\s*$")]
    private static partial Regex Two();
}
