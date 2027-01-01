using System.Globalization;
using System.Numerics;
using Asswipe.Client.Graphics.Overlay;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Maps;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>What the ground can be coloured by in the Map Editor.</summary>
public enum MapGroundShow : byte { Nothing = 0, Height, Slope, Rain, Temperature, Build }

/// <summary>
/// Colours the ground by what it is like, as a field of dots that gets finer the nearer the view is. It is worked out a few dots
/// a frame, and the old field stays until the new one is whole.
/// </summary>
public sealed class MapGroundView(Func<MapEditorRulesPrototype> rules)
{
    private static readonly Vector3 Low = new(0.15f, 0.35f, 1f), Middle = new(0.25f, 0.9f, 0.35f), High = new(1f, 0.25f, 0.15f);
    private const float Alpha = 0.55f;
    /// <summary>A view of more than a quarter of the way round the planet shows nothing more of it.</summary>
    private const double Furthest = Math.PI * 0.5;

    private readonly record struct Field(string Id, MapGroundShow Show, double Step, double Size, double Steepest, int Graded, Vector3D<double> Way);
    private readonly record struct Dot(Vector3D<double> Way, double High, Vector4 Color);

    private Field? _wanted, _shown;
    private List<Dot> _dots = new(), _next = new();
    private int _at;

    public MapGroundShow Show { get; set; }
    /// <summary>How many dots lie on the ground now (tests).</summary>
    public int Count => Show == MapGroundShow.Nothing ? 0 : _dots.Count;

    public static IReadOnlyList<string> Names { get; } = ["Nothing", "Height", "Slope", "Rainfall", "Temperature", "Can I build here"];

    public string Told => Show switch
    {
        MapGroundShow.Height => "Height: blue is at the water, green is half way, red is the highest.",
        MapGroundShow.Slope => $"Slope: blue is flat, red is {rules().SteepestShown:0} degrees or more.",
        MapGroundShow.Rain => "Rainfall: red is dry, blue is wet.",
        MapGroundShow.Temperature => "Temperature: blue is the coldest of this planet, red the hottest.",
        MapGroundShow.Build => "Green can be built on at the chosen size and slope. Red is too steep or under water.",
        _ => "The ground has its own colours."
    };

    public void Draw(OverlayPen pen, MapGlobeCamera camera, EditorViewport view, Vector3D<double> eye, SiteWish wish)
    {
        if (Show == MapGroundShow.Nothing || !camera.Over || camera.Globe.Ground is not { } ground)
        {
            (_wanted, _shown) = (null, null);
            _dots.Clear();
            return;
        }
        var globe = camera.Globe;
        int across = Math.Max(4, rules().GroundDots);
        double step = MapEditorNames.Round(view.Distance * rules().GroundDotsReach / across);
        var way = globe.Way(view.PreciseFocus);
        bool stays = _wanted is { } old && old.Id == globe.Id && Vector3D.Dot(old.Way, way) > Math.Cos(Math.Min(1.0, step * across * 0.1 / globe.Radius));
        var wanted = new Field(globe.Id, Show, step, wish.Size, wish.Steepest, ground.GradeVersion, stays ? _wanted!.Value.Way : way);
        if (_wanted != wanted)
        {
            (_wanted, _at) = (wanted, 0);
            _next.Clear();
        }
        if (_shown != wanted) Grow(globe, wanted, across, wish);
        float size = (float)Math.Clamp(step / Math.Max(1e-9, camera.MetresAPixel) * 0.7, 3.0, 40.0);
        if (_shown?.Id != globe.Id) return;
        foreach (var dot in _dots)
        {
            var at = globe.At(dot.Way, globe.Radius + dot.High);
            if (!globe.Hides(eye, at)) pen.Point(at, dot.Color, size);
        }
    }

    private void Grow(in MapGlobe globe, in Field field, int across, SiteWish wish)
    {
        int all = across * across, until = Math.Min(all, _at + Math.Max(1, rules().GroundDotsAFrame));
        for (; _at < until; _at++)
        {
            double x = (_at % across - (across - 1) * 0.5) * field.Step, z = (_at / across - (across - 1) * 0.5) * field.Step;
            double angle = Math.Sqrt(x * x + z * z) / globe.Radius;
            if (angle > Furthest) continue;
            var way = GroundSite.Beside(field.Way, angle, Math.Atan2(x, -z));
            if (Color(globe, way, wish, field.Step * 0.5) is { } color) _next.Add(new(way, globe.Top(way, field.Step * 0.5), color));
        }
        if (_at < all) return;
        (_dots, _next, _shown) = (_next, _dots, field);
        _next.Clear();
    }

    private Vector4? Color(in MapGlobe globe, in Vector3D<double> way, SiteWish wish, double smallest)
    {
        var ground = globe.Ground!;
        if (Show == MapGroundShow.Build)
            return new(GroundSite.Of(ground, way, Math.Max(1.0, wish.Size * 0.5)).Wrong(wish.Steepest) == null ? Middle : High, Alpha);
        var point = ground.At(way, smallest);
        bool wet = GroundSite.Depth(ground, way, point.Height) > 0.0;
        if (wet && Show is MapGroundShow.Height or MapGroundShow.Slope && wet) return null;
        double low = ground.Climate.HasWater ? ground.SeaLevelMeters : ground.Lowest;
        float share = Show switch
        {
            MapGroundShow.Height => (float)((point.Height - low) / Math.Max(1.0, ground.Highest - low)),
            MapGroundShow.Slope => (float)(GroundSite.Of(ground, way, Math.Max(2.0, smallest), smallest).Slope / rules().SteepestShown),
            MapGroundShow.Rain => 1f - point.Rain,
            _ => (ground.TemperatureCelsiusAt(way, point.Height) - ground.Climate.MinTemperatureC) / MathF.Max(1f, ground.Climate.MaxTemperatureC - ground.Climate.MinTemperatureC)
        };
        share = Math.Clamp(share, 0f, 1f);
        return new(share < 0.5f ? Vector3.Lerp(Low, Middle, share * 2f) : Vector3.Lerp(Middle, High, share * 2f - 1f), Alpha);
    }

    /// <summary>What the readout adds for a place while this is shown.</summary>
    public string Of(in MapGlobe globe, in Vector3D<double> way, SiteWish wish)
    {
        if (globe.Ground is not { } ground) return string.Empty;
        return Show switch
        {
            MapGroundShow.Rain => string.Create(CultureInfo.InvariantCulture, $"   rain {ground.At(way).Rain * 100f:0}%"),
            MapGroundShow.Temperature => string.Create(CultureInfo.InvariantCulture, $"   {ground.TemperatureCelsiusAt(way):0} C"),
            MapGroundShow.Build => "   " + (GroundSite.Of(ground, way, Math.Max(1.0, wish.Size * 0.5)).Wrong(wish.Steepest) ?? "can be built on"),
            _ => string.Empty
        };
    }
}
