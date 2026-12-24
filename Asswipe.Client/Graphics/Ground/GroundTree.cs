using System.Collections.Concurrent;
using System.Numerics;
using Asswipe.Client.Managers;
using Asswipe.Shared.Data.Ground;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Ground;

/// <summary>A patch of ground to draw.</summary>
/// <param name="Middle">From the middle of the planet, at the height of its radius.</param>
/// <param name="Width">How wide it is (m).</param>
/// <param name="Ball">Holds all of it, from its middle and along the planet's axes.</param>
public readonly record struct GroundPiece(uint Mesh, Vector3D<double> Middle, double Width, (Vector3 Middle, float Radius) Ball);

/// <summary>Tells which patches are behind the horizon of an eye, whatever stands there.</summary>
public readonly struct GroundHorizon
{
    private readonly double _x, _y, _z, _reach, _radius;

    public GroundHorizon(PlanetGround ground, in Vector3D<double> eye)
    {
        double low = ground.Radius + ground.Lowest, far = eye.Length;
        _radius = ground.Radius;
        // From deeper than any ground nothing is hidden.
        if (far <= low) { _reach = double.PositiveInfinity; return; }
        (_x, _y, _z) = (eye.X / far, eye.Y / far, eye.Z / far);
        _reach = Math.Acos(low / far) + Math.Acos(low / (ground.Radius + ground.Highest));
    }

    /// <param name="middle">Of the patch, from the middle of the planet at the height of its radius (<see cref="GroundMesher.Middle"/>).</param>
    public bool Hides(in Vector3D<double> middle, double width)
    {
        double angle = _reach + width * 0.75 / _radius;
        return angle < Math.PI && middle.X * _x + middle.Y * _y + middle.Z * _z < Math.Cos(angle) * _radius;
    }
}

/// <summary>
/// The drawn ground of one planet: patches that are cut in four as the camera nears. Patches are made on other threads, and a
/// large one stays until all four that replace it are ready, so there is never a hole.
/// </summary>
public sealed class GroundTree(PlanetGround ground, float relief, VulkanMeshManager meshes) : IDisposable
{
    /// <summary>A patch is cut when the camera is nearer than this many times its width.</summary>
    private const double Near = 2.0;
    private const int MostAtOnce = 3, UploadsPerFrame = 6, KeptFrames = 240;

    private sealed class Made
    {
        public uint Mesh;
        public (Vector3 Middle, float Radius) Ball;
        public int Used;
    }

    private readonly Dictionary<GroundPatch, Made> _patches = new();
    private readonly ConcurrentQueue<(GroundPatch Patch, GroundVertex[] Vertices, (Vector3 Middle, float Radius) Ball)> _done = new();
    private readonly List<GroundPatch> _old = [];
    private readonly List<GroundHorizon> _horizons = [];
    private int _making, _frame;

    /// <summary>What to draw this frame.</summary>
    public List<GroundPiece> Visible { get; } = [];

    /// <summary>Everything the camera should see is there.</summary>
    public bool Settled { get; private set; }

    /// <summary>What an eye, a place from the middle of the planet, can't see for the planet's curve.</summary>
    public GroundHorizon HorizonFrom(in Vector3D<double> eye) => new(ground, eye);

    /// <param name="eyes">The camera and wherever else the planet is looked at from, from its middle.</param>
    /// <param name="cmd">Where new patches are made ready for the rays, outside any rendering pass.</param>
    public void Look(IReadOnlyList<Vector3D<double>> eyes, CommandBuffer cmd)
    {
        _frame++;
        for (int i = 0; i < UploadsPerFrame && _done.TryDequeue(out var done); i++)
        {
            _making--;
            if (_patches.TryGetValue(done.Patch, out var made)) (made.Mesh, made.Ball) = (meshes.UploadPatch(done.Vertices, GroundMesher.Indices, cmd), done.Ball);
        }
        Visible.Clear();
        Settled = true;
        _horizons.Clear();
        foreach (var eye in eyes) _horizons.Add(HorizonFrom(eye));
        for (int side = 0; side < CubeSphere.Sides; side++) Look(new GroundPatch(side, 0, 0, 0), eyes);

        _old.Clear();
        foreach (var (patch, made) in _patches) if (_frame - made.Used > KeptFrames && made.Mesh != 0) _old.Add(patch);
        foreach (var patch in _old)
        {
            meshes.UnloadMesh(_patches[patch].Mesh);
            _patches.Remove(patch);
        }
    }

    private bool Ready(GroundPatch patch)
    {
        if (!_patches.TryGetValue(patch, out var made))
        {
            Settled = false;
            if (_making >= MostAtOnce) return false;
            _making++;
            made = _patches[patch] = new Made();
            Task.Run(() =>
            {
                var vertices = GroundMesher.Build(ground, patch, relief);
                _done.Enqueue((patch, vertices, GroundMesher.Ball(vertices)));
            });
        }
        made.Used = _frame;
        if (made.Mesh == 0) Settled = false;
        return made.Mesh != 0;
    }

    private void Look(GroundPatch patch, IReadOnlyList<Vector3D<double>> eyes)
    {
        var middle = GroundMesher.Middle(ground, patch);
        double width = ground.Radius * Math.PI / 2 / (1 << patch.Level);
        if (Hidden(middle, width) || !Ready(patch)) return;
        if (patch.Level < ground.Levels)
        {
            if (Close(middle, width, eyes))
            {
                bool all = true;
                for (int i = 0; i < 4; i++)
                {
                    var quarter = patch.Quarter(i);
                    double size = width / 2;
                    if (!Hidden(GroundMesher.Middle(ground, quarter), size)) all &= Ready(quarter);
                }
                if (all)
                {
                    for (int i = 0; i < 4; i++) Look(patch.Quarter(i), eyes);
                    return;
                }
            }
        }
        Visible.Add(new GroundPiece(_patches[patch].Mesh, middle, width, _patches[patch].Ball));
    }

    private bool Close(in Vector3D<double> middle, double width, IReadOnlyList<Vector3D<double>> eyes)
    {
        for (int i = 0; i < eyes.Count; i++)
        {
            var eye = eyes[i];
            // As if the camera stood at that height: hills are high next to the finest patches.
            double off = Vector3D.Distance(eye * (middle.Length / Math.Max(eye.Length, 1)), middle), over = Math.Max(0, eye.Length - ground.Radius - ground.Highest);
            if (off * off + over * over < width * Near * width * Near) return true;
        }
        return false;
    }

    private bool Hidden(in Vector3D<double> middle, double width)
    {
        foreach (var horizon in _horizons) if (!horizon.Hides(middle, width)) return false;
        return true;
    }

    public void Dispose()
    {
        foreach (var made in _patches.Values) if (made.Mesh != 0) meshes.UnloadMesh(made.Mesh);
        _patches.Clear();
        Visible.Clear();
    }
}
