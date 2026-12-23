namespace Asswipe.Shared.Data.Body;

/// <summary>How far into the body someone has opened a wound on purpose.</summary>
public enum WoundLayer : byte
{
    /// <summary>Not at all: it is as it came.</summary>
    None,
    /// <summary>Cut open.</summary>
    Skin,
    /// <summary>The muscle is held apart.</summary>
    Muscle,
    /// <summary>The bone is out of the way, and the organs are in reach.</summary>
    Bone,
}
