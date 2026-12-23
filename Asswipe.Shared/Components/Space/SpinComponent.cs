using System.Numerics;

namespace Asswipe.Shared.Components.Space;

/// <summary>
/// Makes a place spin about its middle (<c>- type: Spin</c>, on its map's settings), so that everything in it is pulled away from
/// the axis. A ring that spins about +Y has its floor on the inside. The place stands still in its own coordinates, and the sky turns.
/// </summary>
public struct SpinComponent : IComponent
{
    /// <summary>About each axis.</summary>
    public Vector3 TurnsPerMinute;
}
