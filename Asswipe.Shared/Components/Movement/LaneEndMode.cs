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

