using System.Numerics;
using Asswipe.Client.Audio.Acoustics;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Audio.Mixing;

/// <summary>Turns directions and distances into what each ear hears, for the way the listener is facing.</summary>
public static class EarPlacement
{
    /// <summary>Metres within which a sound stops having a side (it is inside the listener's head).</summary>
    private const float InsideHead = 0.5f;

    /// <param name="volume">Applied to everything (fading out near the sound's furthest distance).</param>
    public static void Place(SourceAcoustics source, in RoomEstimate room, Vector3 forward, Vector3 right, float volume, AcousticsPrototype settings, EarMix mix)
    {
        mix.Taps.Clear();
        float perMetre = AudioFormat.SampleRate / settings.SpeedOfSound;
        foreach (var path in source.Paths)
        {
            float side = Math.Clamp(Vector3.Dot(path.Direction, right), -1f, 1f) * MathF.Min(1f, path.Length / InsideHead);
            float behind = MathF.Max(0f, -Vector3.Dot(path.Direction, forward));
            Vector3 gain = path.Gain * volume;
            gain.Z *= 1f - settings.BehindShadow * behind;

            // Equal power: the two ears' energy always sums to the path's.
            float angle = (side * settings.PanWidth + 1f) * MathF.PI * 0.25f;
            Vector3 shadow = settings.HeadShadow * MathF.Abs(side);
            float delay = path.Length * perMetre;
            float late = settings.EarDelay * AudioFormat.SampleRate * MathF.Abs(side);
            var tap = new EarTap
            {
                Key = path.Key,
                Left = gain * MathF.Cos(angle),
                Right = gain * MathF.Sin(angle),
                LeftDelay = delay,
                RightDelay = delay,
            };
            if (side > 0f) { tap.Left *= Vector3.One - shadow; tap.LeftDelay += late; }
            else { tap.Right *= Vector3.One - shadow; tap.RightDelay += late; }
            mix.Taps.Add(tap);
        }
        mix.Reverb = source.Reverb * volume;
        // Reverb is the third bounce on: it can't beat the direct sound, and trails it by about two crossings of the room.
        float direct = source.Paths.Count > 0 ? source.Paths[0].Length : 0f;
        mix.ReverbDelay = (direct + 2f * room.MeanFreePath) * perMetre;
    }
}
