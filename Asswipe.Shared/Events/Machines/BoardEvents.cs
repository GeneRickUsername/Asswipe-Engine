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
