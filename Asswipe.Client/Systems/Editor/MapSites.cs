using System.Globalization;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Maps;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>The Map Editor's "Find a site": how big, how steep and how near to water, and the best places of the planet for it.</summary>
public sealed class MapSites(MapEditorSystem editor)
{
    private readonly List<(double Latitude, double Longitude)> _found = new();

    private MapEditorRulesPrototype Rules => editor.Rules;
    public int Size { get; set; } = 1;
    public int Slope { get; set; } = 1;
    public bool Coast { get; set; }

    public SiteWish Wish => new(Rules.SiteSizes[Math.Clamp(Size, 0, Rules.SiteSizes.Length - 1)], Rules.SiteSlopes[Math.Clamp(Slope, 0, Rules.SiteSlopes.Length - 1)], Coast ? Rules.CoastWithin : 0.0);

    public static string SizeText(float size) => string.Create(CultureInfo.InvariantCulture, $"Site {size:0} m");
    public static string SlopeText(float slope) => string.Create(CultureInfo.InvariantCulture, $"Up to {slope:0} deg");

    /// <summary>Searches the planet under the view.</summary>
    public IReadOnlyList<string> List()
    {
        _found.Clear();
        if (!editor.GlobeView.Over || editor.GlobeView.Globe is not { Ground: { } ground } globe)
        {
            editor.Say("Go to a planet with ground first.");
            return [];
        }
        var names = new List<string>();
        var here = globe.Way(editor.View.PreciseFocus);
        foreach (var (way, site) in SiteFinder.Find(ground, Wish, Rules.SitePoints, Rules.MostSites, Math.Max(Wish.Size * 2.0, globe.Radius * Rules.SitesApart)))
        {
            var (latitude, longitude) = globe.Coordinates(globe.At(way, globe.Radius));
            _found.Add((latitude, longitude));
            double far = Math.Acos(Math.Clamp(Vector3D.Dot(here, way), -1.0, 1.0)) * globe.Radius;
            names.Add(string.Create(CultureInfo.InvariantCulture, $"{latitude:0.0000}, {longitude:0.0000}   {site.Slope:0.0} deg, {far / 1000.0:0.0} km away"));
        }
        editor.Say(names.Count > 0 ? $"The {names.Count} flattest sites. Pick one to fly there." : "No place is that big and flat. Try a smaller site or a steeper slope.");
        return names;
    }

    public void Pick(int index)
    {
        if (index >= 0 && index < _found.Count) editor.GoTo(_found[index].Latitude, _found[index].Longitude);
    }
}
