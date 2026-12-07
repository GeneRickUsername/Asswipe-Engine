namespace Asswipe.Shared.Components.Movement;

/// <summary>What happens when a character walks off one end of a lane track.</summary>
public enum LaneEndMode : byte
{
    /// <summary>Arena when a free-roam zone lies just past the end, otherwise Block.</summary>
    Auto,
    /// <summary>The character stops at the end (clamped to the track).</summary>
    Block,
    /// <summary>The character walks off the end into free 3D (arena) movement; walking back onto the track returns to lanes.</summary>
    Arena,
}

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

    public LaneTrackComponent() { LaneCount = 5; LaneWidth = 1.6f; HalfLength = 0f; EndMin = EndMax = LaneEndMode.Auto; }

    public readonly LaneEndMode End(int side) => side < 0 ? EndMin : EndMax;
}
