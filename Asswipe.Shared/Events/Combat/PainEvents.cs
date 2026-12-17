namespace Asswipe.Shared.Events.Combat;

/// <summary>
/// Raised before a hit's pain check so modifiers can change the damage threshold (Constitution × 0.02 to start with).
/// Handlers change <see cref="Threshold"/>.
/// </summary>
public struct PainThresholdEvent
{
    public Entity Target;
    public float Damage;
    public float Threshold;
}

/// <summary>
/// Raised before a pain or oxygen roll is compared, so modifiers can change the line (Constitution × 0.01 to start with).
/// Handlers change <see cref="Line"/>.
/// </summary>
public struct PainLineEvent
{
    public Entity Target;
    public float Line;
}
