namespace Asswipe.Shared.Events.Combat;

/// <summary>
/// Raised before a pain or oxygen roll is compared, so modifiers can change the line (Constitution Ã— 0.01 to start with).
/// Handlers change <see cref="Line"/>.
/// </summary>
public struct PainLineEvent
{
    public Entity Target;
    public float Line;
}

