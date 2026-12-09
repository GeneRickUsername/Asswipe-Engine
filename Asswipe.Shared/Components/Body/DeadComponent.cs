namespace Asswipe.Shared.Components.Body;

/// <summary>
/// Marks a dead character. There are no hit points: a character dies when its body fails, and BodySystem adds this then
/// (a destroyed brain, a heart that stopped long enough for the oxygen to run out, or too much blood lost; see
/// BodySystem, CirculationSystem). The server adds it for a shot through the brain. Healing removes it
/// (BodySystem.Restore). Replicates, so every client sees the death.
/// </summary>
public struct DeadComponent : IComponent
{
    /// <summary>What killed it ("brain destroyed", "heart stopped", "blood loss", ...).</summary>
    public string Cause;

    public DeadComponent() { Cause = string.Empty; }
    public DeadComponent(string cause) { Cause = cause; }
}
