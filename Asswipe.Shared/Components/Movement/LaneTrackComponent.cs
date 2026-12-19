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
    /// <summary>Half length of the track along +X (m); 0 = endless. What the ends do is <see cref="EndMin"/> / <see cref="EndMax"/>.</summary>
    public float HalfLength;
    /// <summary>The end at -X (only with a <see cref="HalfLength"/>).</summary>
    public LaneEndMode EndMin;
    /// <summary>The end at +X (only with a <see cref="HalfLength"/>).</summary>
    public LaneEndMode EndMax;

    /// <summary>A character is on the track only within this margin (m) beyond its outer lanes (and inside its length); everywhere else is free (arena) movement.</summary>
    public float CaptureMargin;
    /// <summary>Within this distance (m) outside the capture zone, a free character is drawn onto the track ...</summary>
    public float PullRange;
    /// <summary>... at up to this speed (m/s), unless it is moving away.</summary>
    public float PullSpeed;
    /// <summary>How far (m) past an Arena end the track still captures a character, how far above or below it (m), and how high a free character is still pulled.</summary>
    public float EndRunOff, HeightLimit, PullHeightLimit;

    public LaneTrackComponent() { LaneCount = 5; LaneWidth = 1.6f; HalfLength = 0f; EndMin = EndMax = LaneEndMode.Auto; CaptureMargin = 0.6f; PullRange = 2.5f; PullSpeed = 1.8f; EndRunOff = 2f; HeightLimit = 6f; PullHeightLimit = 2f; }

    public readonly LaneEndMode End(int side) => side < 0 ? EndMin : EndMax;
}

