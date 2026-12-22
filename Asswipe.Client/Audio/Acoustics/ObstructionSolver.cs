using System.Numerics;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Acoustics;

/// <summary>The straight way to a sound, and when something is in the way, what gets through it and around it.</summary>
public sealed class ObstructionSolver
{
    /// <summary>Wavelength (m) in the middle of each band: low bends round corners, high doesn't.</summary>
    private static readonly Vector3 Wavelengths = new(1.4f, 0.34f, 0.06f);
    /// <summary>Thinnest wall counted (m), so a sheet still blocks something.</summary>
    private const float MinThickness = 0.01f;

    private readonly AcousticsPrototype _settings;

    public ObstructionSolver(AcousticsPrototype settings) => _settings = settings;

    /// <summary>Whether geometry is between the two points, ignoring the last <paramref name="margin"/> metres.</summary>
    public static bool Blocked(IAcousticScene scene, Vector3 from, Vector3 to, float margin, out AcousticHit hit)
    {
        hit = default;
        Vector3 d = to - from;
        float distance = d.Length();
        float reach = distance - margin;
        return reach > 0f && scene.Trace(from, d / distance, reach, out hit);
    }

    public AcousticPath Solve(IAcousticScene scene, Vector3 listener, Vector3 source, float reference, out bool occluded)
    {
        Vector3 d = source - listener;
        float distance = d.Length();
        Vector3 direction = distance > 1e-3f ? d / distance : Vector3.UnitY;
        var path = new AcousticPath { Kind = AcousticPathKind.Direct, Direction = direction, Length = distance, Gain = Vector3.One };

        occluded = Blocked(scene, listener, source, _settings.SourceMargin, out var near);
        if (occluded)
        {
            float back = scene.Trace(source, -direction, distance, out var far) ? far.Distance : 0f;
            float span = MathF.Max(distance - near.Distance - back, MinThickness);
            Vector3 through = Through(near, far.Material == null ? near : far, span);
            Vector3 around = Around(scene, listener, source, listener + direction * (near.Distance + span * 0.5f), direction, distance, out var bend, out float detour);
            path.Gain = Vector3.SquareRoot(through * through + around * around);
            if (around.Y > through.Y)
            {
                path.Direction = Vector3.Normalize(bend - listener);
                path.Length = distance + detour;
                path.PointA = bend;
                path.Bounces = 1;
            }
        }
        path.Gain *= AcousticSolver.AirGain(_settings, path.Length) * (reference / MathF.Max(distance, reference));
        return path;
    }

    /// <summary>
    /// One object: its own loss, 6 dB more per doubling of the thickness crossed (the mass law). Two different ones (the
    /// near and far wall of a room between): both losses, at their nominal thickness, since what is between them isn't known.
    /// </summary>
    private static Vector3 Through(in AcousticHit near, in AcousticHit far, float span)
    {
        var material = near.Material;
        Vector3 loss = near.Surface == far.Surface
            ? material.TransmissionLoss + new Vector3(6f * MathF.Log2(span / MathF.Max(material.Thickness, MinThickness)))
            : material.TransmissionLoss + far.Material.TransmissionLoss;
        return AcousticSolver.FromDb(-Vector3.Max(loss, Vector3.Zero));
    }

    /// <summary>
    /// The shortest clear detour past the obstacle, tried above, below and to both sides. Maekawa's formula turns the extra
    /// distance into a loss: the more wavelengths longer the way round is, the less gets there.
    /// </summary>
    private Vector3 Around(IAcousticScene scene, Vector3 listener, Vector3 source, Vector3 middle, Vector3 direction, float distance, out Vector3 bend, out float detour)
    {
        bend = middle;
        detour = float.MaxValue;
        Vector3 side = Vector3.Normalize(Vector3.Cross(direction, MathF.Abs(direction.Y) < 0.95f ? Vector3.UnitY : Vector3.UnitX));
        Vector3 up = Vector3.Cross(side, direction);
        foreach (float radius in _settings.BendRadii)
        {
            for (int i = 0; i < 4; i++)
            {
                Vector3 point = middle + (i < 2 ? side : up) * ((i & 1) == 0 ? radius : -radius);
                float extra = Vector3.Distance(listener, point) + Vector3.Distance(point, source) - distance;
                if (extra >= detour) continue;
                if (Blocked(scene, listener, point, 0f, out _) || Blocked(scene, point, source, _settings.SourceMargin, out _)) continue;
                detour = extra;
                bend = point;
            }
        }
        if (detour == float.MaxValue) return Vector3.Zero;
        Vector3 fresnel = new Vector3(2f * detour) / Wavelengths;
        return new Vector3(Bend(fresnel.X), Bend(fresnel.Y), Bend(fresnel.Z));
    }

    /// <summary>10 log10(3 + 20 N) dB, as an amplitude.</summary>
    private static float Bend(float fresnel) => 1f / MathF.Sqrt(3f + 20f * fresnel);
}
