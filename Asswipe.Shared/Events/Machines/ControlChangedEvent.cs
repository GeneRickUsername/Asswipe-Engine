namespace Asswipe.Shared.Events.Machines;

/// <summary>A quantised control or a detent selector moved to another step.</summary>
public struct ControlChangedEvent { public float Value; public int Step; public int PreviousStep; }

