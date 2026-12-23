using Asswipe.Shared.Components.Body;

namespace Asswipe.Shared.Data.Body;

/// <summary>One leg of a body, by its bones.</summary>
public sealed class Leg
{
    /// <summary>The bone at the ankle.</summary>
    public string Foot = string.Empty;
    /// <summary>The bone at the toes. The middle of the sole is halfway to it. Empty: the foot is a point.</summary>
    public string Toe = string.Empty;
    /// <summary>Whose wounds it has. None for an extra leg, which is always whole.</summary>
    public Limb? Limb;

    /// <summary>The two legs of a person.</summary>
    public static readonly IReadOnlyList<Leg> Person =
    [
        new() { Foot = "foot.L", Toe = "toe.L", Limb = Components.Body.Limb.LegL },
        new() { Foot = "foot.R", Toe = "toe.R", Limb = Components.Body.Limb.LegR },
    ];
}
