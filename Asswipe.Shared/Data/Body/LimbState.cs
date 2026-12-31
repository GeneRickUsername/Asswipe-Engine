namespace Asswipe.Shared.Data.Body;

/// <summary>How an arm or leg is attached.</summary>
public enum LimbState : byte
{
    On,
    /// <summary>In its place, but not joined yet: it does nothing.</summary>
    Loose,
    Gone,
}
