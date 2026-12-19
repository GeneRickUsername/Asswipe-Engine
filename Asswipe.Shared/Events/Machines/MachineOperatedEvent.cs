namespace Asswipe.Shared.Events.Machines;

/// <summary>Raised on the machine entity (it has MachineComponent) when a character starts or stops operating it.</summary>
public struct MachineOperatedEvent { public Entity Operator; public bool Entered; }
