namespace Asswipe.Shared.Events.Machines;

/// <summary>Raised on a machine when a net of its board changes level.</summary>
public struct PinChangedEvent
{
    public string Net;
    public float Level, Previous;
}

/// <summary>Raised on a machine when one of its board's actuators comes on. What gameplay listens to.</summary>
public struct ActuatorFiredEvent
{
    public string Id;
    /// <summary>Who was at the machine, or <see cref="Arch.Core.Entity.Null"/>.</summary>
    public Arch.Core.Entity Operator;
}

/// <summary>Raised on a chair or machine that lost some of its integrity (<see cref="Asswipe.Shared.Components.Cars.BoltedComponent"/>).</summary>
public record struct BoltsHarmedEvent(float Harm, float Left);

/// <summary>
/// Sent when something came off a board or its bay: a loose item where it came off. Whoever runs the world puts it into the
/// hand, or lets it fall when that is not free.
/// </summary>
/// <param name="Hand">The number of a hand, <see cref="NoHand"/> or <see cref="AnyHand"/>.</param>
public record struct BoardItemMadeEvent(Arch.Core.Entity Actor, Arch.Core.Entity Item, int Hand)
{
    public const int NoHand = -1, AnyHand = -2;
}
