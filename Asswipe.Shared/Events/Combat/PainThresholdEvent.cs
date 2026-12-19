namespace Asswipe.Shared.Events.Combat;

/// <summary>
/// Raised before a hit's pain check so modifiers can change the damage threshold (Constitution Ã— 0.02 to start with).
/// Handlers change <see cref="Threshold"/>.
/// </summary>
public struct PainThresholdEvent
{
    public Entity Target;
    public float Damage;
    public float Threshold;
}

