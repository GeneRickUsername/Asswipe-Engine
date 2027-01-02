using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Spawning;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>What the Map Editor writes over the view: the names of places, a scale, and what the ground under the mouse is like.</summary>
public sealed class MapEditorNames(MapEditorSystem editor, PrototypeManager proto)
{
    private const string Prototype = "MapPlaceName";
    private const float LetterWidth = 7f, Height = 16f, Beside = 10f, WidestScale = 130f;

    private readonly List<Entity> _labels = new();
    private readonly List<(Vector2 At, Vector2 Size, string Text, int More)> _shown = new();
    private Entity _root = Entity.Null, _readout, _scale, _scaleText;
    private (Vector2 Mouse, Vector3D<double> Eye, bool Over, MapGroundShow Show, Asswipe.Shared.Maps.SiteWish Wish) _read;
    private double _lastScaleRound = double.NaN;
    private float _lastScaleWidth = float.NaN;
    private long _lastReadTick;
    private string _cachedBiomeBody = string.Empty;
    private BiomePrototype[] _cachedBiomes = [];

    /// <summary>The names on the view now (tests).</summary>
    public IEnumerable<string> Shown => _shown.Select(Text);
    public string Readout { get; private set; } = string.Empty;
    /// <summary>Something to say at a place, such as why a thing can't go there.</summary>
    public (Vector3D<double> At, string Text)? Note { get; set; }

    public void Attach(Entity root)
    {
        _root = root;
        _labels.Clear();
        _readout = proto.FindWidget(root, "ReadoutLabel");
        _scale = proto.FindWidget(root, "ScaleBar");
        _scaleText = proto.FindWidget(root, "ScaleLabel");
        _read = default;
        _lastScaleRound = double.NaN;
        _lastScaleWidth = float.NaN;
        _lastReadTick = 0;
    }

    public void Detach()
    {
        // They went with the screen.
        _labels.Clear();
        _shown.Clear();
        _root = Entity.Null;
    }

    private static string Text((Vector2 At, Vector2 Size, string Text, int More) of) => of.More > 0 ? $"{of.Text}  +{of.More}" : of.Text;

    public void Draw(MapGlobeCamera camera, IEnumerable<(Vector3D<double> At, string Name)> places)
    {
        if (!_root.IsAlive()) return;
        Names(camera, places);
        Scale(camera);
        Read(camera);
    }

    /// <summary>Names that would lie over each other become one, which says how many it stands for.</summary>
    private void Names(MapGlobeCamera camera, IEnumerable<(Vector3D<double> At, string Name)> places)
    {
        _shown.Clear();
        if (Note is { } note && EditorViewport.TryProject(note.At, out var beside, 1f))
            _shown.Add((beside + new Vector2(Beside, -Height * 0.5f), new Vector2((note.Text.Length + 4) * LetterWidth, Height), note.Text, 0));
        if (editor.View.Distance > editor.Rules.NamesFrom)
        {
            var eye = editor.EyePosition;
            foreach (var (at, name) in places)
            {
                if (camera.Over && camera.Globe.Hides(eye, at) || !EditorViewport.TryProject(at, out var screen, 1f)) continue;
                var corner = screen + new Vector2(Beside, -Height * 0.5f);
                var size = new Vector2((name.Length + 4) * LetterWidth, Height);
                int over = _shown.FindIndex(s => corner.X < s.At.X + s.Size.X && s.At.X < corner.X + size.X && corner.Y < s.At.Y + s.Size.Y && s.At.Y < corner.Y + size.Y);
                if (over == 0 && Note is { } said && _shown[0].Text == said.Text) continue;
                if (over >= 0) _shown[over] = _shown[over] with { More = _shown[over].More + 1 };
                else if (_shown.Count < editor.Rules.MostNames) _shown.Add((corner, size, name, 0));
            }
        }
        while (_labels.Count < _shown.Count)
        {
            var label = proto.SpawnWidget(Prototype, parent: proto.FindWidget(_root, "Names"));
            if (label == Entity.Null) break;
            _labels.Add(label);
        }
        for (int i = 0; i < _labels.Count; i++)
        {
            if (!_labels[i].IsAlive()) continue;
            _labels[i].Get<WidgetComponent>().Visible = i < _shown.Count;
            if (i >= _shown.Count) continue;
            _labels[i].Get<WidgetTextComponent>().Text = Text(_shown[i]);
            var screen = _root.Get<WidgetRectComponent>().ComputedPosition;
            Asswipe.Client.Systems.UI.WorldLabels.MoveTo(_labels[i], _shown[i].At, _shown[i].At - screen);
        }
    }

    private void Scale(MapGlobeCamera camera)
    {
        if (!_scale.IsAlive() || !_scaleText.IsAlive()) return;
        double pixel = camera.MetresAPixel, round = Round(pixel * WidestScale);
        float width = (float)(round / Math.Max(1e-9, pixel));
        if (MathF.Abs(width - _lastScaleWidth) > 0.25f)
        {
            _lastScaleWidth = width;
            _scale.Get<WidgetRectComponent>().Size.X = width;
        }
        if (round != _lastScaleRound)
        {
            _lastScaleRound = round;
            _scaleText.Get<WidgetTextComponent>().Text = Length(round);
        }
    }

    /// <summary>The biggest of 1, 2 or 5 with noughts that isn't more.</summary>
    public static double Round(double most)
    {
        if (!(most > 0.0)) return 1.0;
        double ten = Math.Pow(10.0, Math.Floor(Math.Log10(most)));
        return most >= 5.0 * ten ? 5.0 * ten : most >= 2.0 * ten ? 2.0 * ten : ten;
    }

    private static string Length(double m) => m >= 1000.0 ? StampForm.Metres(m) : m.ToString("0.##", CultureInfo.InvariantCulture) + " m";

    private void Read(MapGlobeCamera camera)
    {
        if (!_readout.IsAlive()) return;
        var now = (Input.MousePosition, editor.EyePosition, camera.Over, editor.GroundView.Show, editor.Sites.Wish);
        if (now == _read) return;
        // Throttle expensive terrain raymarch + slope/biome sampling while moving mouse/camera (keeps immediate first read & show/wish changes).
        long tick = System.Diagnostics.Stopwatch.GetTimestamp();
        bool sameContext = now.Over == _read.Over && now.Show == _read.Show && now.Wish == _read.Wish && _lastReadTick != 0;
        if (sameContext && System.Diagnostics.Stopwatch.GetElapsedTime(_lastReadTick, tick).TotalMilliseconds < 65.0)
            return;
        _read = now;
        _lastReadTick = tick;
        Readout = Ground(camera);
        _readout.Get<WidgetTextComponent>().Text = Readout;
    }

    private string Ground(MapGlobeCamera camera)
    {
        if (!camera.Over) return string.Empty;
        if (!camera.TryUnder(Input.MousePosition, out var at)) return camera.Globe.Id;
        var globe = camera.Globe;
        var way = globe.Way(at);
        var (latitude, longitude) = globe.Coordinates(at);
        string where = string.Create(CultureInfo.InvariantCulture, $"{globe.Id}  {latitude:0.0000}, {longitude:0.0000}");
        if (globe.Ground is not { } ground) return where;
        double land = globe.Land(way), water = ground.WaterLevelAt(way);
        if (water > land) return where + string.Create(CultureInfo.InvariantCulture, $"   water {water - land:0} m deep");
        float faces = Vector3.Dot(ground.Facing(way), way.ToFloat());
        double slope = Math.Acos(Math.Clamp(faces, -1f, 1f)) * 180.0 / Math.PI;
        var planet = editor.Bodies.PlanetOf(globe.Id);
        string cover = string.Empty;
        if (planet != Entity.Null)
        {
            var of = planet.Get<PlanetComponent>();
            if (!string.Equals(_cachedBiomeBody, globe.Id, StringComparison.Ordinal) || _cachedBiomes.Length == 0)
            {
                _cachedBiomeBody = globe.Id;
                _cachedBiomes = of.BiomeList.Select(b => proto.TryIndex<BiomePrototype>(b.Id)).OfType<BiomePrototype>().ToArray();
            }
            double sea = double.IsNaN(water) ? land : water;
            cover = "   " + GroundCover.Of(ground.At(way), faces, (float)((sea - land) / Math.Max(1f, of.MaxElevationInMeters)), _cachedBiomes).ToString().ToLowerInvariant();
        }
        // Counted from the sea where there is one.
        double high = ground.Climate.HasWater ? land - ground.SeaLevelMeters : land;
        return where + string.Create(CultureInfo.InvariantCulture, $"   {high:0} m high   slope {slope:0} deg{cover}") + editor.GroundView.Of(globe, way, editor.Sites.Wish);
    }
}
