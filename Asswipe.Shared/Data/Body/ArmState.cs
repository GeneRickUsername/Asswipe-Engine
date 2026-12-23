namespace Asswipe.Shared.Data.Body;

/// <summary>How an arm is attached.</summary>
public enum ArmState : byte
{
    On,
    /// <summary>In its place, but not joined yet: it does nothing.</summary>
    Loose,
    Gone,
}
