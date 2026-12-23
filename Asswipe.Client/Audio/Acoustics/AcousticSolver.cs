using System.Numerics;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Acoustics;

/// <summary>
/// Works out every way a sound reaches the listener:
/// <list type="bullet">
/// <item>straight, or when that is blocked, muffled through the wall and bent around its edges (<see cref="ObstructionSolver"/>);</item>
/// <item>distinct echoes, mirrored off one or two flat surfaces (<see cref="EchoSolver"/>);</item>
/// <item>the rest, sampled over the listener's bounces (<see cref="ListenerFan"/>): the first two bounces' scatter as one
/// arrival, which is what comes through a doorway when the source is out of sight, and later ones as reverb.</item>
/// </list>
/// One solver works on one sound at a time. Several can share a scene and a fan that nothing is changing.
/// </summary>
public sealed class AcousticSolver
{
    /// <summary>Bounces up to this many belong to the scattered arrival, later ones to the reverb.</summary>
    private const int EarlyBounces = 2;
    private const int DirectKey = 0, ScatteredKey = 1;

    private readonly AcousticsPrototype _settings;
    private readonly ObstructionSolver _obstruction;
    private readonly EchoSolver _echoes;

    public AcousticSolver(AcousticsPrototype settings)
    {
        _settings = settings;
        _obstruction = new ObstructionSolver(settings);
        _echoes = new EchoSolver(settings);
    }

    /// <param name="referenceDistance">Metres at which the source has gain 1.</param>
    /// <param name="elapsed">Seconds since this source was last solved (ignored the first time).</param>
    public void Solve(IAcousticScene scene, ListenerFan fan, Vector3 listener, Vector3 source, float referenceDistance, float elapsed, SourceAcoustics result)
    {
        referenceDistance = MathF.Max(referenceDistance, 0.01f);
        result.Paths.Clear();
        var direct = _obstruction.Solve(scene, listener, source, referenceDistance, out result.Occluded);
        direct.Key = DirectKey;
        result.Paths.Add(direct);
        SampleFan(scene, fan, source, referenceDistance, elapsed, result);
        _echoes.Solve(scene, fan.Planes, listener, source, referenceDistance, result.Paths);
    }

    /// <summary>Solves a sound that may come through a wormhole: like the mouth itself making the sound, and what is lost on the other side on top.</summary>
    public void Solve(IAcousticScene scene, ListenerFan fan, Vector3 listener, Vector3 source, in SoundRoute route, float referenceDistance, float elapsed, SourceAcoustics result)
    {
        result.Take(route);
        Solve(scene, fan, listener, route.From, route.Reference, elapsed, result);
        if (route.Hole == null) return;
        // Only what stands in the way counts here: the distance is in the scale already.
        var there = _obstruction.Solve(scene, route.Exit, source, referenceDistance, out bool blocked);
        float far = Vector3.Distance(route.Exit, source);
        Vector3 kept = there.Gain * (route.Scale * MathF.Max(far, referenceDistance) / referenceDistance);
        for (int i = 0; i < result.Paths.Count; i++)
        {
            var path = result.Paths[i];
            path.Gain *= kept;
            path.Length += there.Length;
            result.Paths[i] = path;
        }
        result.Reverb *= kept;
        result.Occluded |= blocked;
    }

    /// <summary>
    /// Sums the light a surface would throw at the listener if the source were a lamp: each bounce that sees the source
    /// passes on throughput * cos / distance^2, averaged over the directions looked in (the 4 is 4 pi of directions times
    /// Lambert's 1 / pi).
    /// </summary>
    private void SampleFan(IAcousticScene scene, ListenerFan fan, Vector3 source, float reference, float elapsed, SourceAcoustics result)
    {
        int rays = Math.Clamp(result.Primed ? _settings.SourceRays : _settings.FirstSourceRays, 1, fan.RayCount);
        int stride = fan.RayCount / rays;
        Vector3 early = Vector3.Zero, late = Vector3.Zero, arrival = Vector3.Zero;
        float length = 0f, weight = 0f;
        for (int i = 0; i < rays; i++)
        {
            var bounces = fan.BouncesOf((result.Cursor + i * stride) % fan.RayCount);
            for (int order = 0; order < bounces.Length; order++)
            {
                ref readonly var bounce = ref bounces[order];
                Vector3 toSource = source - bounce.Position;
                float distance = toSource.Length();
                float facing = distance > 1e-3f ? Vector3.Dot(bounce.Normal, toSource) / distance : 0f;
                if (facing <= 0f) continue;
                if (ObstructionSolver.Blocked(scene, bounce.Position + bounce.Normal * ListenerFan.Lift, source, _settings.SourceMargin, out _)) continue;

                float near = MathF.Max(distance, reference);
                float total = bounce.Travelled + distance;
                Vector3 air = AirGain(total);
                Vector3 energy = bounce.Throughput * air * air * (facing * reference * reference / (near * near));
                if (order < EarlyBounces)
                {
                    // The mirrored share of these is in the echoes already.
                    energy *= bounce.Scattering;
                    early += energy;
                    arrival += bounce.Arrival * energy.Y;
                    length += total * energy.Y;
                    weight += energy.Y;
                }
                else
                {
                    late += energy;
                    // Bounces past the last one traced carry on losing the same share each time.
                    if (order == fan.MaxBounces - 1) late += energy * fan.Room.Survival / (Vector3.One - fan.Room.Survival);
                }
            }
        }
        result.Cursor = (result.Cursor + 1) % fan.RayCount;

        float scale = 4f / rays;
        float blend = result.Primed ? 1f - MathF.Exp(-elapsed / MathF.Max(_settings.SmoothTime, 1e-3f)) : 1f;
        result.ScatteredEnergy = Vector3.Lerp(result.ScatteredEnergy, early * scale, blend);
        result.ReverbEnergy = Vector3.Lerp(result.ReverbEnergy, late * scale, blend);
        if (weight > 0f)
        {
            float turn = result.ScatteredLength > 0f ? blend : 1f;
            result.ScatteredDirection = Vector3.Lerp(result.ScatteredDirection, arrival / weight, turn);
            result.ScatteredLength += (length / weight - result.ScatteredLength) * turn;
        }
        result.Primed = true;

        result.Reverb = Vector3.Min(Vector3.SquareRoot(result.ReverbEnergy) * _settings.ReverbGain, new Vector3(_settings.MaxReverb));
        Vector3 scattered = Vector3.Min(Vector3.SquareRoot(result.ScatteredEnergy), Vector3.One);
        if (scattered.Y < _settings.MinEchoGain) return;
        // Heard from all around, the directions cancel out; what is left of them is still the best single one.
        Vector3 from = result.ScatteredDirection;
        result.Paths.Add(new AcousticPath
        {
            Key = ScatteredKey,
            Kind = AcousticPathKind.Scattered,
            Direction = from.LengthSquared() > 1e-8f ? Vector3.Normalize(from) : Vector3.UnitY,
            Length = result.ScatteredLength,
            Gain = scattered,
        });
    }

    private Vector3 AirGain(float length) => AirGain(_settings, length);

    /// <summary>Amplitude left after <paramref name="length"/> metres of air.</summary>
    public static Vector3 AirGain(AcousticsPrototype settings, float length) => FromDb(settings.AirLoss * -length);

    /// <summary>Amplitude for a level in dB, per band.</summary>
    public static Vector3 FromDb(Vector3 db) => new(MathF.Pow(10f, db.X / 20f), MathF.Pow(10f, db.Y / 20f), MathF.Pow(10f, db.Z / 20f));
}
