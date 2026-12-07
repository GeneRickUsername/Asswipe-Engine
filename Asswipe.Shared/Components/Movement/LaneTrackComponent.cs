namespace Asswipe.Shared.Components.Movement;

/// <summary>
/// A combat plane (<c>- type: LaneTrack</c>) on an entity with a Transform: <see cref="LaneCount"/> parallel lanes running
/// along the transform's +X, spaced <see cref="LaneWidth"/> apart along its +Z (lane 0 is the furthest toward -Z, the middle
/// lane passes through the transform's position). The combat camera watches from the +Z side, so +X reads as screen-right
/// and higher lanes are nearer the camera. Characters in lane mode move freely along the track and hop between
/// lanes (move up/down, or sidestep for a fast evasive hop).
/// </summary>
public struct LaneTrackComponent : IComponent
{
    public int LaneCount;
    public float LaneWidth;
    /// <summary>Half length of the track along +X (m); characters stop at the ends. 0 = endless.</summary>
    public float HalfLength;

    public LaneTrackComponent() { LaneCount = 5; LaneWidth = 1.6f; HalfLength = 0f; }
}
