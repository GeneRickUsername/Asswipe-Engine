using System.Numerics;

namespace Asswipe.Client.Audio.Acoustics;

/// <summary>The world as sound sees it: the game's static geometry, or a room made up by a test.</summary>
public interface IAcousticScene
{
    /// <summary>Nearest surface along the unit <paramref name="direction"/>. Called from several threads at once, so it may only read the world.</summary>
    bool Trace(Vector3 origin, Vector3 direction, float maxDistance, out AcousticHit hit);
}
