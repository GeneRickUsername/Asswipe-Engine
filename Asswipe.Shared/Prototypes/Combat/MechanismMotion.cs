namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>How a weapon's working part moves on its frame.</summary>
public enum MechanismMotion : byte
{
    /// <summary>Straight along its axis (a slide, a bolt, a magazine).</summary>
    Slide = 0,
    /// <summary>Round its axis (a hammer, a crane, a hinged trigger).</summary>
    Turn,
}
