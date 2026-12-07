using System.Numerics;

namespace Asswipe.Shared.Components.Movement;

/// <summary>
/// A box (<c>- type: FreeRoamZone</c>) around an entity's Transform where combat opens into full 3D: characters inside
/// switch from lane movement to tank controls (turn + forward/back + strafe sidesteps). Leaving the box glides them back
/// onto the nearest lane of the track.
/// </summary>
public struct FreeRoamZoneComponent : IComponent
{
    /// <summary>Half extents in the zone's local frame (m).</summary>
    public Vector3 HalfExtents;

    public FreeRoamZoneComponent() { HalfExtents = new Vector3(6f, 4f, 6f); }
}
