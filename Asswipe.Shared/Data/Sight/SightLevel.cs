namespace Asswipe.Shared.Data.Sight;

/// <summary>How far off something is still worth telling a player about.</summary>
public enum SightLevel : byte
{
    /// <summary>Items and other small things.</summary>
    Small,
    /// <summary>People, machines and vehicles.</summary>
    Large,
    /// <summary>Planets, seen from anywhere.</summary>
    Everywhere,
}
