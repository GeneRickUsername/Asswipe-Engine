using System.Collections.Concurrent;
using Asswipe.Client.Managers;
using Asswipe.Shared.Data.Ground;
using Silk.NET.Maths;

namespace Asswipe.Client.Graphics.Ground;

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
        public int Used;
    }

    private readonly Dictionary<GroundPatch, Made> _patches = new();
    private readonly ConcurrentQueue<(GroundPatch Patch, GroundVertex[] Vertices)> _done = new();
    private readonly List<GroundPatch> _old = [];
    private int _making, _frame;

    /// <summary>What to draw this frame: the mesh, its middle from the middle of the planet, and how wide it is (m).</summary>
    public List<(uint Mesh, Vector3D<double> Middle, double Width)> Visible { get; } = [];

    /// <summary>Everything the camera should see is there.</summary>
    public bool Settled { get; private set; }

    public void Look(in Vector3D<double> eye) => Look([eye]);

    /// <param name="eyes">The camera and wherever else the planet is looked at from, from its middle.</param>
    public void Look(IReadOnlyList<Vector3D<double>> eyes)
    {
        _frame++;
        for (int i = 0; i < UploadsPerFrame && _done.TryDequeue(out var done); i++)
        {
            _making--;
            if (_patches.TryGetValue(done.Patch, out var made)) made.Mesh = meshes.UploadDynamicMesh(done.Vertices, GroundMesher.Indices);
        }
        Visible.Clear();
        Settled = true;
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
            Task.Run(() => _done.Enqueue((patch, GroundMesher.Build(ground, patch, relief))));
        }
        made.Used = _frame;
        if (made.Mesh == 0) Settled = false;
        return made.Mesh != 0;
    }

    private void Look(GroundPatch patch, IReadOnlyList<Vector3D<double>> eyes)
    {
        var middle = GroundMesher.Middle(ground, patch);
        double width = ground.Radius * Math.PI / 2 / (1 << patch.Level);
        if (Hidden(middle, width, eyes) || !Ready(patch)) return;
        if (patch.Level < ground.Levels)
        {
            if (Close(middle, width, eyes))
            {
                bool all = true;
                for (int i = 0; i < 4; i++)
                {
                    var quarter = patch.Quarter(i);
                    double size = width / 2;
                    if (!Hidden(GroundMesher.Middle(ground, quarter), size, eyes)) all &= Ready(quarter);
                }
                if (all)
                {
                    for (int i = 0; i < 4; i++) Look(patch.Quarter(i), eyes);
                    return;
                }
            }
        }
        Visible.Add((_patches[patch].Mesh, middle, width));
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

    private bool Hidden(in Vector3D<double> middle, double width, IReadOnlyList<Vector3D<double>> eyes)
    {
        for (int i = 0; i < eyes.Count; i++) if (!Hidden(middle, width, eyes[i])) return false;
        return true;
    }

    /// <summary>Behind the horizon, whatever stands there.</summary>
    private bool Hidden(in Vector3D<double> middle, double width, in Vector3D<double> eye)
    {
        double low = ground.Radius + ground.Lowest, far = eye.Length;
        if (far <= low) return false;
        double angle = Math.Acos(Math.Clamp(Vector3D.Dot(middle, eye) / (middle.Length * far), -1, 1));
        return angle > Math.Acos(low / far) + Math.Acos(low / (ground.Radius + ground.Highest)) + width * 0.75 / ground.Radius;
    }

    public void Dispose()
    {
        foreach (var made in _patches.Values) if (made.Mesh != 0) meshes.UnloadMesh(made.Mesh);
        _patches.Clear();
        Visible.Clear();
    }
}
