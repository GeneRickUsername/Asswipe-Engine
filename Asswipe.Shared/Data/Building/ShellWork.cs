namespace Asswipe.Shared.Data.Building;

/// <summary>What a step does to the front of a machine shell.</summary>
public enum ShellWork : byte
{
    /// <summary>It is about the whole object.</summary>
    None,
    /// <summary>Saws a hole.</summary>
    Cut,
    /// <summary>Puts what is in hand into a hole.</summary>
    Fit,
    /// <summary>Screws down what is in a hole.</summary>
    Fasten,
    /// <summary>Puts in the mount for a board.</summary>
    Mount,
}
