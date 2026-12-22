using System.Numerics;

namespace Asswipe.Client.Audio.Acoustics;

/// <summary>A flat surface in view of the listener, which can mirror sound.</summary>
public sealed class ReflectionPlane
{
    public int Id;
    public Vector3 Point, Normal;
    /// <summary>Rays that landed on it lately: how much of the view it fills.</summary>
    public float Weight;
    public int LastLap;

    /// <summary>Metres in front of the plane (negative: behind).</summary>
    public float Side(Vector3 p) => Vector3.Dot(p - Point, Normal);

    public Vector3 Mirror(Vector3 p) => p - Normal * (2f * Side(p));
}
