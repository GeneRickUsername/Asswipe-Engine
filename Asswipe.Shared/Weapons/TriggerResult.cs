using Asswipe.Shared.Components.Weapons;

namespace Asswipe.Shared.Weapons;

/// <summary>What one trigger press did.</summary>
public enum TriggerResult : byte
{
    /// <summary>Nothing happened (safety on, hammer down, slide open, busy, or the trigger was not reset).</summary>
    Blocked = 0,
    /// <summary>The hammer fell on an empty or spent chamber.</summary>
    Click,
    /// <summary>A round fired and the action cycled.</summary>
    Fired,
}

