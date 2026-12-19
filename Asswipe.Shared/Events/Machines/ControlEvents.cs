namespace Asswipe.Shared.Events.Machines;

// Raised on the control entity (it has MachineControlComponent); handle with [Event] void On(Entity<MachineControlComponent> ent, ref ...).

/// <summary>A button or switch went down (past 80 percent of its travel; a latching one toggles on).</summary>
public struct ControlPressedEvent { public bool Latched; }

/// <summary>A button or switch came back up (below 50 percent of its travel; a latching one does not raise this).</summary>
public struct ControlReleasedEvent { }

/// <summary>A quantised control or a detent selector moved to another step.</summary>
public struct ControlChangedEvent { public float Value; public int Step; public int PreviousStep; }
