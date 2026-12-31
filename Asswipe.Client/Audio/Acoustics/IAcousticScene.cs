using Silk.NET.Maths;
using System.Numerics;

namespace Asswipe.Client.Audio.Acoustics;

/// <summary>The world as sound sees it: the game's static geometry, or a room made up by a test.</summary>
public interface IAcousticScene
{
    /// <summary>Where the scene's places are measured from, in the world. It is near the listener, where floats are fine enough.</summary>
    Vector3D<double> Origin => default;

    /// <summary>Nearest surface along the unit <paramref name="direction"/>. Called from several threads at once, so it may only read the world.</summary>
    bool Trace(Vector3 origin, Vector3 direction, float maxDistance, out AcousticHit hit);
}
