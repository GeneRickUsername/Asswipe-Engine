using System.Numerics;
using Asswipe.Client.Graphics.Overlay;
using Asswipe.Client.Systems.Spawning;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Prototypes.Maps;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The flat patch the Map Editor works on near the ground of a planet: east is X, south is Z, counted from where the view came down.
/// It stays put until the view has gone a good way off, so the grid lies still and things snap to the same lines.
/// </summary>
public sealed class MapWorkArea(Func<MapEditorRulesPrototype> rules)
{
    private static readonly Vector4 Color = new(1f, 1f, 1f, 0.16f);
    private const int Lines = 6;
    private const int Size = 2 * Lines + 1;

    private MapGlobe _globe;
    private Vector3D<double> _middle;
    private Quaternion<double> _turn = Quaternion<double>.Identity;
    private Vector3D<double>[,] _net = new Vector3D<double>[Size, Size];
    private Vector3D<double>[,] _netScratch = new Vector3D<double>[Size, Size];
    private (double X, double Z, double Step, int Graded, Vector3D<double> Middle)? _laid;

    public bool On { get; private set; }
    public Vector3D<double> Middle => _middle;
    /// <summary>How far apart the lines of the grid are now (m).</summary>
    public double Step { get; private set; }

    /// <param name="held">Something is being moved, so the patch stays where it is.</param>
    public void Sync(MapGlobeCamera camera, EditorViewport view, bool held)
    {
        bool was = On;
        On = camera.Over && camera.Globe.Ground != null && view.Distance < rules().WorkFrom;
        if (!On) return;
        bool same = was && _globe.Id == camera.Globe.Id;
        _globe = camera.Globe;
        if (same && (held || (view.PreciseFocus - _middle).Length < rules().WorkReach)) return;
        var way = _globe.Way(view.PreciseFocus);
        _middle = _globe.At(way, _globe.Radius + _globe.Top(way));
        _turn = _globe.Level(_middle);
    }

    /// <summary>How far east and south of the middle a point is.</summary>
    public Vector2D<double> To(in Vector3D<double> at)
    {
        var from = Vector3D.Transform(at - _globe.Middle, Quaternion<double>.Conjugate(_turn));
        double scale = (_middle - _globe.Middle).Length / Math.Max(1.0, from.Y);
        return new(from.X * scale, from.Z * scale);
    }

    /// <summary>A place of the patch on the ground or the water, or so many metres over it.</summary>
    public Vector3D<double> From(Vector2D<double> flat, double over = 0.0)
    {
        var way = _globe.Way(_middle + Vector3D.Transform(new Vector3D<double>(flat.X, 0.0, flat.Y), _turn));
        return _globe.At(way, _globe.Radius + _globe.Top(way) + over);
    }

    /// <summary>How high (m) something is over the ground or the water.</summary>
    public double Over(in Vector3D<double> at) => (at - _globe.Middle).Length - _globe.Radius - _globe.Top(_globe.Way(at));

    public static Vector2D<double> Snap(Vector2D<double> flat, double grid) =>
        grid <= 0.0 ? flat : new(Math.Round(flat.X / grid) * grid, Math.Round(flat.Y / grid) * grid);

    /// <summary>The grid lies on the ground. It gets wider with the view, but never finer than what things snap to.</summary>
    public void Draw(OverlayPen pen, EditorViewport view, double grid)
    {
        if (!On) return;
        Step = Math.Max(grid, MapEditorNames.Round(view.Distance * rules().GridShare));
        var middle = Snap(To(view.PreciseFocus), Step);
        var now = (X: middle.X, Z: middle.Y, Step, Graded: _globe.Ground?.GradeVersion ?? 0, Middle: _middle);
        if (_laid != now)
        {
            double lift = Step * 0.01;
            bool shifted = false;
            if (_laid is { } prev && prev.Step == now.Step && prev.Graded == now.Graded && prev.Middle == now.Middle && Step > 1e-6)
            {
                int dx = (int)Math.Round((now.X - prev.X) / Step);
                int dz = (int)Math.Round((now.Z - prev.Z) / Step);
                if (Math.Abs(dx) < Size && Math.Abs(dz) < Size)
                {
                    for (int i = 0; i < Size; i++)
                        for (int k = 0; k < Size; k++)
                        {
                            int si = i + dx, sk = k + dz;
                            _netScratch[i, k] = (uint)si < Size && (uint)sk < Size
                                ? _net[si, sk]
                                : From(new(middle.X + (i - Lines) * Step, middle.Y + (k - Lines) * Step), lift);
                        }
                    (_net, _netScratch) = (_netScratch, _net);
                    shifted = true;
                }
            }
            if (!shifted)
            {
                for (int i = 0; i < Size; i++)
                    for (int k = 0; k < Size; k++)
                        _net[i, k] = From(new(middle.X + (i - Lines) * Step, middle.Y + (k - Lines) * Step), lift);
            }
            _laid = now;
        }
        for (int i = 0; i < Size; i++)
            for (int k = 1; k < Size; k++)
            {
                pen.Line(_net[i, k - 1], _net[i, k], Color, 1.1f);
                pen.Line(_net[k - 1, i], _net[k, i], Color, 1.1f);
            }
    }
}
