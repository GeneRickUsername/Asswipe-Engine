namespace Asswipe.Engine;

/// <summary>
/// Marks a method as an <see cref="EventBus"/> handler.
/// Third-party game modules and mods can control execution relative to engine handlers using
/// <see cref="Priority"/> (lower runs first; default 0), <see cref="Before"/>, and <see cref="After"/>
/// so they can inspect, mutate, cancel, or append addendums to engine events without modifying engine code.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class EventAttribute : Attribute
{
    /// <summary>Lower values run earlier (e.g. -100 runs before default engine handlers at 0; +100 runs as a post-addendum).</summary>
    public int Priority { get; set; } = 0;

    /// <summary>Declaring system/handler types that this handler must run BEFORE.</summary>
    public Type[]? Before { get; set; }

    /// <summary>Declaring system/handler types that this handler must run AFTER.</summary>
    public Type[]? After { get; set; }
}
