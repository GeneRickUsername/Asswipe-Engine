namespace Asswipe.Shared.Events.Machines;

/// <summary>A button or switch went down (past 80 percent of its travel; a latching one toggles on).</summary>
public struct ControlPressedEvent { public bool Latched; }

