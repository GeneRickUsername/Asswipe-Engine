using System.Numerics;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Acoustics;

/// <summary>
/// Distinct echoes: a flat surface mirrors a sound, so its echo comes from the source's mirror image, at the image's
/// distance. Each candidate is then checked with rays, since real walls end and things stand in the way.
/// </summary>
public sealed class EchoSolver
{
    /// <summary>How far (m) the traced wall may be from where the mirror says it is.</summary>
    private const float Tolerance = 0.12f;

    private readonly AcousticsPrototype _settings;
    private readonly List<AcousticPath> _found = new();

    public EchoSolver(AcousticsPrototype settings) => _settings = settings;

    /// <summary>Adds the loudest echoes to <paramref name="paths"/>.</summary>
    public void Solve(IAcousticScene scene, IReadOnlyList<ReflectionPlane> planes, Vector3 listener, Vector3 source, float reference, List<AcousticPath> paths)
    {
        _found.Clear();
        int first = Math.Min(planes.Count, _settings.MirrorPlanes), second = Math.Min(first, _settings.SecondOrderPlanes);
        for (int i = 0; i < first; i++)
        {
            var near = planes[i];
            if (near.Side(listener) <= ListenerFan.Lift) continue;
            OneBounce(scene, near, listener, source, reference);
            for (int j = 0; i < second && j < second; j++)
                if (j != i) TwoBounces(scene, near, planes[j], listener, source, reference);
        }
        _found.Sort((a, b) => b.Gain.Y.CompareTo(a.Gain.Y));
        for (int i = 0; i < Math.Min(_found.Count, _settings.MaxEchoes); i++) paths.Add(_found[i]);
    }

    private void OneBounce(IAcousticScene scene, ReflectionPlane plane, Vector3 listener, Vector3 source, float reference)
    {
        // A sound on the surface itself has its echo inside the direct sound.
        if (plane.Side(source) <= _settings.SourceMargin) return;
        Vector3 image = plane.Mirror(source);
        float length = Vector3.Distance(listener, image);
        if (reference / MathF.Max(length, reference) < _settings.MinEchoGain) return;
        if (!Reflects(scene, plane, listener, image, out var point, out var kept)) return;
        if (ObstructionSolver.Blocked(scene, point + plane.Normal * ListenerFan.Lift, source, _settings.SourceMargin, out _)) return;
        Add(plane.Id, listener, image, length, kept, reference, point, default, 1);
    }

    /// <summary>Source to <paramref name="far"/> to <paramref name="near"/> to listener.</summary>
    private void TwoBounces(IAcousticScene scene, ReflectionPlane near, ReflectionPlane far, Vector3 listener, Vector3 source, float reference)
    {
        if (far.Side(source) <= _settings.SourceMargin) return;
        Vector3 image = far.Mirror(source);
        if (near.Side(image) <= ListenerFan.Lift) return;
        Vector3 image2 = near.Mirror(image);
        float length = Vector3.Distance(listener, image2);
        if (reference / MathF.Max(length, reference) < _settings.MinEchoGain) return;
        if (!Reflects(scene, near, listener, image2, out var a, out var keptA)) return;
        Vector3 leave = a + near.Normal * ListenerFan.Lift;
        if (far.Side(leave) <= ListenerFan.Lift) return;
        if (!Reflects(scene, far, leave, image, out var b, out var keptB)) return;
        if (ObstructionSolver.Blocked(scene, b + far.Normal * ListenerFan.Lift, source, _settings.SourceMargin, out _)) return;
        Add(HashCode.Combine(near.Id, far.Id), listener, image2, length, keptA * keptB, reference, a, b, 2);
    }

    /// <summary>Whether the ray toward the mirror image really meets the wall where the plane is, and the amplitude the wall mirrors.</summary>
    private static bool Reflects(IAcousticScene scene, ReflectionPlane plane, Vector3 from, Vector3 image, out Vector3 point, out Vector3 kept)
    {
        point = kept = default;
        Vector3 direction = Vector3.Normalize(image - from);
        float closing = -Vector3.Dot(direction, plane.Normal);
        if (closing <= 1e-4f) return false;
        float expected = plane.Side(from) / closing;
        if (!scene.Trace(from, direction, expected + Tolerance, out var hit) || MathF.Abs(hit.Distance - expected) > Tolerance) return false;
        point = from + direction * hit.Distance;
        kept = Vector3.SquareRoot(hit.Material.Reflectance * (1f - Math.Clamp(hit.Material.Scattering, 0f, 1f)));
        return true;
    }

    private void Add(int key, Vector3 listener, Vector3 image, float length, Vector3 kept, float reference, Vector3 a, Vector3 b, int bounces)
    {
        Vector3 gain = kept * AcousticSolver.AirGain(_settings, length) * (reference / MathF.Max(length, reference));
        if (gain.Y < _settings.MinEchoGain) return;
        _found.Add(new AcousticPath
        {
            // Clear of the direct and scattered paths' keys; one-bounce keys stay below two-bounce ones.
            Key = bounces == 1 ? key + 1 : key | 1 << 30,
            Kind = AcousticPathKind.Echo,
            Direction = Vector3.Normalize(image - listener),
            Length = length,
            Gain = gain,
            PointA = a,
            PointB = b,
            Bounces = bounces,
        });
    }
}
