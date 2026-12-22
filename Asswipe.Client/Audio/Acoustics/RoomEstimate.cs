using System.Numerics;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Acoustics;

/// <summary>What the bounces say about the space around the listener.</summary>
public struct RoomEstimate
{
    /// <summary>Seconds for the reverb to fall by 60 dB [low, mid, high]; 0 in the open.</summary>
    public Vector3 DecayTime;
    /// <summary>Average metres between bounces.</summary>
    public float MeanFreePath;
    /// <summary>Average share of the energy left after one more bounce, counting what escapes to the sky as lost.</summary>
    public Vector3 Survival;
    /// <summary>Share of the rays that left without hitting anything.</summary>
    public float Openness;

    private const float SixtyDb = 13.8155f; // ln(10^6)

    /// <summary>
    /// Eyring's reverb time from traced rays: a sound loses -ln(survival) per bounce, one bounce every mean free path, plus
    /// what the air takes on the way.
    /// </summary>
    public static RoomEstimate From(float length, int hits, int escapes, Vector3 reflectance, float openness, AcousticsPrototype settings)
    {
        var room = new RoomEstimate { Openness = openness };
        if (hits == 0) return room;
        room.MeanFreePath = length / hits;
        room.Survival = Vector3.Clamp(reflectance / (hits + escapes), Vector3.Zero, new Vector3(0.995f));
        for (int band = 0; band < 3; band++)
        {
            float air = settings.AirLoss[band] * room.MeanFreePath * MathF.Log(10f) / 10f;
            float loss = -MathF.Log(MathF.Max(room.Survival[band], 1e-6f)) + air;
            float time = SixtyDb / loss * room.MeanFreePath / settings.SpeedOfSound;
            room.DecayTime[band] = MathF.Min(time, settings.MaxReverbTime);
        }
        return room;
    }
}
