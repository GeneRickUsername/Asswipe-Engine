using System.Numerics;

namespace Asswipe.Client.Audio.Acoustics;

/// <summary>How one sound currently reaches the listener, as last worked out by <see cref="AcousticSolver"/>.</summary>
public sealed class SourceAcoustics
{
    public readonly List<AcousticPath> Paths = new();
    /// <summary>Amplitude [low, mid, high] of its reverb.</summary>
    public Vector3 Reverb;
    /// <summary>Something solid is on the straight line to it.</summary>
    public bool Occluded;

    // Running averages of the randomly sampled part.
    internal bool Primed;
    /// <summary>Which of the listener's rays it is tested against next.</summary>
    internal int Cursor;
    internal Vector3 ScatteredEnergy, ReverbEnergy, ScatteredDirection;
    internal float ScatteredLength;

    /// <summary>The way it takes; another one starts the averages anew.</summary>
    public SoundRoute Route { get; private set; }

    internal void Take(in SoundRoute route)
    {
        if (Route.Hole?.Near.Center != route.Hole?.Near.Center) Primed = false;
        Route = route;
    }

    /// <summary>The loudest path's middle band.</summary>
    public float Loudness
    {
        get
        {
            float loudest = Reverb.Y;
            foreach (var path in Paths) loudest = MathF.Max(loudest, path.Gain.Y);
            return loudest;
        }
    }
}
