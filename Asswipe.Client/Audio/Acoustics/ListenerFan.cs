using System.Numerics;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Acoustics;

/// <summary>
/// Rays sent out from the listener in every direction and bounced around the world, a few per frame. A path works the same
/// both ways, so everything they touch is somewhere sound can come from: every sound in the scene shares these bounces and
/// only has to ask which of them it can see (<see cref="AcousticSolver"/>). They also give the reverb time and the flat
/// surfaces that make distinct echoes.
/// </summary>
public sealed class ListenerFan
{
    /// <summary>One surface point sound can arrive by.</summary>
    public struct Bounce
    {
        public Vector3 Position, Normal;
        /// <summary>The way the listener hears it from: the first leg's direction.</summary>
        public Vector3 Arrival;
        /// <summary>Energy kept over every bounce so far, this one included.</summary>
        public Vector3 Throughput;
        /// <summary>Metres from the listener along the path.</summary>
        public float Travelled;
        public float Scattering;
    }

    /// <summary>Metres a ray starts off the surface it left.</summary>
    public const float Lift = 0.01f;
    private const float SameNormal = 0.995f, SamePlane = 0.1f;
    private const float GoldenAngle = 2.3999632f;

    private struct RayStats
    {
        public float Length;
        public bool Escaped;
        public Vector3 Reflectance;
    }

    private readonly AcousticsPrototype _settings;
    private readonly int _seed;
    private readonly Action<int> _traceJob;
    private readonly Bounce[] _bounces;
    private readonly int[] _counts;
    private readonly RayStats[] _stats;
    private readonly List<ReflectionPlane> _planes = new();
    private Vector3 _last;
    private bool _traced;
    private int _next, _lap, _planeId, _sampled;
    private IAcousticScene _scene = null!;

    public int RayCount { get; }
    public int MaxBounces { get; }
    /// <summary>Flat surfaces in view, largest first.</summary>
    public IReadOnlyList<ReflectionPlane> Planes => _planes;
    public RoomEstimate Room { get; private set; }

    public ListenerFan(AcousticsPrototype settings, int seed = 1)
    {
        _settings = settings;
        _seed = seed;
        _traceJob = i => TraceRay(_scene, _last, _next + i);
        RayCount = Math.Max(8, settings.FanRays);
        MaxBounces = Math.Max(1, settings.MaxBounces);
        _bounces = new Bounce[RayCount * MaxBounces];
        _counts = new int[RayCount];
        _stats = new RayStats[RayCount];
    }

    public ReadOnlySpan<Bounce> BouncesOf(int ray) => _bounces.AsSpan(ray * MaxBounces, _counts[ray]);

    /// <summary>Forgets the world (another map).</summary>
    public void Reset() => _traced = false;

    /// <summary>Refreshes one frame’s budget even after a change of space.</summary>
    /// <param name="workers">Shares the rays out when there are enough of them. What comes out is the same with or without.</param>
    public void Update(IAcousticScene scene, Vector3 listener, RayWorkers? workers = null)
    {
        int rays = Math.Clamp(_settings.RaysPerFrame, 1, RayCount);
        if (!_traced || Vector3.Distance(listener, _last) > _settings.TeleportDistance)
        {
            _planes.Clear();
            Array.Clear(_counts);
            _next = 0;
            _traced = true;
            _sampled = 0;
        }
        _sampled = Math.Min(RayCount, _sampled + rays);
        _last = listener;
        _scene = scene;
        while (rays > 0)
        {
            int batch = Math.Min(rays, RayCount - _next);
            if (workers != null && batch >= _settings.MinSharedFanRays) workers.Run(batch, _traceJob);
            else for (int i = 0; i < batch; i++) _traceJob(i);

            // Every ray may add to the same planes, so that part goes one by one.
            for (int ray = _next; ray < _next + batch; ray++)
                if (_counts[ray] > 0) SeePlane(_bounces[ray * MaxBounces].Position, _bounces[ray * MaxBounces].Normal);
            rays -= batch;
            _next += batch;
            if (_next < RayCount) continue;
            _next = 0;
            EndLap();
        }
        Room = EstimateRoom();
    }

    /// <summary>Directions spread evenly over the sphere; each lap turns them so the gaps get looked into too.</summary>
    private Vector3 DirectionOf(int ray)
    {
        float y = 1f - 2f * (ray + 0.5f) / RayCount;
        float around = GoldenAngle * ray + _lap;
        float r = MathF.Sqrt(MathF.Max(0f, 1f - y * y));
        return new Vector3(r * MathF.Cos(around), y, r * MathF.Sin(around));
    }

    /// <summary>Writes only this ray's own slots, and draws from its own random numbers: rays can be traced at the same time.</summary>
    private void TraceRay(IAcousticScene scene, Vector3 origin, int ray)
    {
        var random = new RayRandom(_seed, _lap, ray);
        Vector3 arrival = DirectionOf(ray), direction = arrival, throughput = Vector3.One;
        var stats = new RayStats();
        int count = 0;
        while (count < MaxBounces)
        {
            if (!scene.Trace(origin, direction, _settings.MaxRayLength, out var hit))
            {
                stats.Escaped = true;
                break;
            }
            Vector3 point = origin + direction * hit.Distance;
            stats.Length += hit.Distance;
            stats.Reflectance += hit.Material.Reflectance;
            throughput *= hit.Material.Reflectance;
            _bounces[ray * MaxBounces + count] = new Bounce
            {
                Position = point,
                Normal = hit.Normal,
                Arrival = arrival,
                Throughput = throughput,
                Travelled = stats.Length,
                Scattering = Math.Clamp(hit.Material.Scattering, 0f, 1f),
            };
            count++;
            direction = random.NextSingle() < hit.Material.Scattering ? Scatter(hit.Normal, ref random) : Vector3.Normalize(Vector3.Reflect(direction, hit.Normal));
            origin = point + hit.Normal * Lift;
        }
        _counts[ray] = count;
        _stats[ray] = stats;
    }

    /// <summary>A direction off a rough surface, likelier the closer it is to the normal (Lambert).</summary>
    private static Vector3 Scatter(Vector3 normal, ref RayRandom random)
    {
        float y = 1f - 2f * random.NextSingle(), around = MathF.Tau * random.NextSingle();
        float r = MathF.Sqrt(MathF.Max(0f, 1f - y * y));
        Vector3 d = normal + new Vector3(r * MathF.Cos(around), y, r * MathF.Sin(around));
        return d.LengthSquared() > 1e-6f ? Vector3.Normalize(d) : normal;
    }

    private void SeePlane(Vector3 point, Vector3 normal)
    {
        foreach (var plane in _planes)
        {
            if (Vector3.Dot(plane.Normal, normal) < SameNormal || MathF.Abs(plane.Side(point)) > SamePlane) continue;
            plane.Weight++;
            plane.LastLap = _lap;
            return;
        }
        _planes.Add(new ReflectionPlane { Id = ++_planeId, Point = point, Normal = normal, Weight = 1f, LastLap = _lap });
    }

    private void EndLap()
    {
        _planes.RemoveAll(p => p.LastLap < _lap - 1);
        _planes.Sort((a, b) => b.Weight.CompareTo(a.Weight));
        foreach (var plane in _planes) plane.Weight *= 0.5f;
        _lap++;
    }

    private RoomEstimate EstimateRoom()
    {
        float length = 0f;
        int hits = 0, escapes = 0;
        Vector3 reflectance = Vector3.Zero;
        for (int ray = 0; ray < _sampled; ray++)
        {
            length += _stats[ray].Length;
            hits += _counts[ray];
            reflectance += _stats[ray].Reflectance;
            if (_stats[ray].Escaped) escapes++;
        }
        return RoomEstimate.From(length, hits, escapes, reflectance, escapes / (float)_sampled, _settings);
    }
}
