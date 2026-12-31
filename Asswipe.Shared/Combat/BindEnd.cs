namespace Asswipe.Shared.Combat;

/// <summary>How a bind ended.</summary>
public enum BindEnd : byte
{
    /// <summary>The surfaces came apart, or a fighter could not go on.</summary>
    Slipped,
    TimedOut,
    Pushed,
    Wound,
    Disengaged,
}
