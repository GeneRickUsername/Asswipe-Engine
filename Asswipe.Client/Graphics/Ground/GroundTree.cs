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
    public bool Hides(in Vector3D<double> middle, double width) => Hides(middle, new Limit(this, width));

    /// <summary>The same with what is the same for every patch of that width.</summary>
    public bool Hides(in Vector3D<double> middle, in Limit limit) => middle.X * _x + middle.Y * _y + middle.Z * _z < limit.Along;

    /// <summary>How far towards the eye the middle of a patch of some width has to be to be seen.</summary>
    public readonly struct Limit
    {
        public readonly double Along;

        public Limit(in GroundHorizon horizon, double width)
        {
            double angle = horizon._reach + width * 0.75 / horizon._radius;
            Along = angle < Math.PI ? Math.Cos(angle) * horizon._radius : double.NegativeInfinity;
        }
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
    /// <summary>An eye that moved less than this (m) sees the same patches.</summary>
    private const double Still = 0.05;
    private const int MostAtOnce = 24, UploadsPerFrame = 24;
    /// <summary>Patches that nobody looked at for so many frames go once there are more than <see cref="Kept"/>. Until then they stay, since one often
    /// looks back, as at a wormhole.</summary>
    private const int KeptFrames = 240, Kept = 800;
    private const int SweepEvery = 32;

    private sealed class Node(GroundPatch patch, Vector3D<double> middle, double width)
    {
        public readonly GroundPatch Patch = patch;
        public readonly Vector3D<double> Middle = middle;
        public readonly double Width = width;
        public Node[]? Quarters;
        public bool Making;
        /// <summary>0 until it is made.</summary>
        public uint Mesh;
        public int Version = -1;
        public (Vector3 Middle, float Radius) Ball;
        public int Used;
    }

    /// <summary>An eye, and what is worked out once for all patches: where it would be at the height of the radius, how far it is over the highest
    /// ground, squared, and for each level what the horizon hides.</summary>
    private readonly record struct Eye(Vector3D<double> Place, Vector3D<double> Level, double Over, GroundHorizon Horizon, GroundHorizon.Limit[] Limits);

    private readonly Node[] _sides = [.. Enumerable.Range(0, CubeSphere.Sides).Select(side => NodeOf(ground, new GroundPatch(side, 0, 0, 0)))];
    private readonly ConcurrentQueue<(Node Node, int Version, GroundVertex[] Vertices, (Vector3 Middle, float Radius) Ball)> _done = new();
    private readonly List<Eye> _eyes = [];
    private int _making, _frame, _made;
    private int _gradeVersion = ground.GradeVersion;
    private double _maxPatchRange = double.PositiveInfinity;
    private double _lastMaxPatchRange = double.PositiveInfinity;

    /// <summary>What to draw this frame.</summary>
    public List<GroundPiece> Visible { get; } = [];
    public PlanetGround Ground => ground;

    /// <summary>Everything the camera should see is there.</summary>
    public bool Settled { get; private set; }

    /// <summary>What an eye, a place from the middle of the planet, can't see for the planet's curve.</summary>
    public GroundHorizon HorizonFrom(in Vector3D<double> eye) => new(ground, eye);

    /// <param name="eyes">The camera and wherever else the planet is looked at from, from its middle.</param>
    /// <param name="cmd">Where new patches are made ready for the rays, outside any rendering pass.</param>
    /// <param name="maxPatchRange">Maximum distance (m) from any eye to keep terrain patches; 0 skips all patches (SPOM orbital tier).</param>
    public void Look(IReadOnlyList<Vector3D<double>> eyes, CommandBuffer cmd, double maxPatchRange = double.PositiveInfinity)
    {
        int gv = ground.GradeVersion;
        if (gv != _gradeVersion)
        {
            _gradeVersion = gv;
            Settled = false;
        }
        bool rangeChanged = Math.Abs(maxPatchRange - _lastMaxPatchRange) > 250.0
            || (maxPatchRange <= 0.0) != (_lastMaxPatchRange <= 0.0)
            || double.IsInfinity(maxPatchRange) != double.IsInfinity(_lastMaxPatchRange);
        if (!rangeChanged && Settled && _done.IsEmpty && Same(eyes)) return;
        _frame++;
        _maxPatchRange = maxPatchRange;
        _lastMaxPatchRange = maxPatchRange;
        for (int i = 0; i < UploadsPerFrame && _done.TryDequeue(out var done); i++)
        {
            _making--;
            done.Node.Making = false;
            if (done.Version != _gradeVersion) continue;
            if (done.Node.Mesh != 0) Unload(done.Node);
            _made++;
            (done.Node.Mesh, done.Node.Version, done.Node.Ball) = (meshes.UploadPatch(done.Vertices, GroundMesher.Indices, cmd), done.Version, done.Ball);
        }
        Visible.Clear();
        Settled = true;
        _eyes.Clear();
        foreach (var eye in eyes) _eyes.Add(EyeAt(eye));
        if (maxPatchRange > 0.0)
            foreach (var side in _sides) if (!Hidden(side)) Look(side);

        if (_made > Kept && _frame % SweepEvery == 0) foreach (var side in _sides) Sweep(side);
    }

    private bool Same(IReadOnlyList<Vector3D<double>> eyes)
    {
        if (eyes.Count != _eyes.Count) return false;
        for (int i = 0; i < eyes.Count; i++) if (Apart(eyes[i], _eyes[i].Place) > Still * Still) return false;
        return true;
    }

    private Eye EyeAt(in Vector3D<double> eye)
    {
        var horizon = HorizonFrom(eye);
        var limits = new GroundHorizon.Limit[ground.Levels + 1];
        for (int level = 0; level < limits.Length; level++) limits[level] = new GroundHorizon.Limit(horizon, WidthAt(ground, level));
        double far = eye.Length, over = Math.Max(0, far - ground.Radius - ground.Highest);
        return new Eye(eye, eye * (ground.Radius / Math.Max(far, 1)), over * over, horizon, limits);
    }

    private static double WidthAt(PlanetGround ground, int level) => ground.Radius * Math.PI / 2 / (1 << level);

    private static Node NodeOf(PlanetGround ground, GroundPatch patch) => new(patch, GroundMesher.Middle(ground, patch), WidthAt(ground, patch.Level));

    private static double Apart(in Vector3D<double> a, in Vector3D<double> b)
    {
        double x = a.X - b.X, y = a.Y - b.Y, z = a.Z - b.Z;
        return x * x + y * y + z * z;
    }

    private bool Ready(Node node, bool allowRebuild = true)
    {
        if (node.Mesh == 0 || (allowRebuild && node.Version != _gradeVersion))
        {
            Settled = false;
            if (!node.Making && _making < MostAtOnce)
            {
                _making++;
                node.Making = true;
                int ver = _gradeVersion;
                Task.Run(() =>
                {
                    var vertices = GroundMesher.Build(ground, node.Patch, relief);
                    _done.Enqueue((node, ver, vertices, GroundMesher.Ball(vertices)));
                });
            }
        }
        node.Used = _frame;
        return node.Mesh != 0;
    }

    /// <summary>Takes a patch that isn't hidden, or those that replace it.</summary>
    private void Look(Node node)
    {
        bool split = node.Patch.Level < ground.Levels && Close(node);
        // When terrain grading changes (_gradeVersion), skip queuing invisible coarse parent patches and
        // rebuild the visible leaf patches directly under the camera/settlement FIRST (1-2 frames instead of ~100)!
        if (!Ready(node, allowRebuild: !split)) return;
        if (split)
        {
            var quarters = node.Quarters ??= [.. Enumerable.Range(0, 4).Select(i => NodeOf(ground, node.Patch.Quarter(i)))];
            bool all = true;
            int seen = 0;
            for (int i = 0; i < 4; i++)
            {
                if (Hidden(quarters[i])) continue;
                seen |= 1 << i;
                bool childWillSplit = quarters[i].Patch.Level < ground.Levels && Close(quarters[i]);
                all &= Ready(quarters[i], allowRebuild: !childWillSplit);
            }
            if (all)
            {
                for (int i = 0; i < 4; i++) if ((seen >> i & 1) != 0) Look(quarters[i]);
                return;
            }
        }
        Visible.Add(new GroundPiece(node.Mesh, node.Middle, node.Width, node.Ball));
    }

    private bool Close(Node node)
    {
        double near = node.Width * Near;
        // As if the camera stood at that height: hills are high next to the finest patches.
        foreach (var eye in _eyes) if (Apart(eye.Level, node.Middle) + eye.Over < near * near) return true;
        return false;
    }

    private bool Hidden(Node node)
    {
        bool limited = double.IsFinite(_maxPatchRange);
        double reachSq = 0.0;
        if (limited)
        {
            double reach = _maxPatchRange + node.Width * 0.85 + Math.Max(0.0, ground.Highest - ground.Lowest);
            reachSq = reach * reach;
        }
        foreach (var eye in _eyes)
        {
            if (eye.Horizon.Hides(node.Middle, eye.Limits[node.Patch.Level])) continue;
            if (limited && Apart(eye.Place, node.Middle) > reachSq) continue;
            return false;
        }
        return true;
    }

    /// <summary>Lets go of old patches. Tells whether anything is left of this one and what it was cut into.</summary>
    private bool Sweep(Node node)
    {
        if (node.Quarters is { } quarters)
        {
            bool any = false;
            foreach (var quarter in quarters) any |= Sweep(quarter);
            if (!any) node.Quarters = null;
        }
        if (node.Mesh != 0 && _frame - node.Used > KeptFrames) Unload(node);
        return node.Mesh != 0 || node.Making || node.Quarters != null;
    }

    private void Unload(Node node)
    {
        meshes.UnloadMesh(node.Mesh);
        node.Mesh = 0;
        _made--;
    }

    public void Dispose()
    {
        void All(Node node)
        {
            if (node.Mesh != 0) Unload(node);
            foreach (var quarter in node.Quarters ?? []) All(quarter);
        }
        foreach (var side in _sides) All(side);
        Visible.Clear();
        Settled = false;
    }
}
