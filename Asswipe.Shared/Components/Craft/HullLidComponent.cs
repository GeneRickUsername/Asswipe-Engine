using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Craft;

/// <summary>The lid of a hatch or door that was stamped into a hull. Its <see cref="Cars.HatchComponent"/> opens it.</summary>
public struct HullLidComponent : IComponent
{
    public Entity Hull;
    /// <summary>Which stamp it is from (see <see cref="Asswipe.Shared.Craft.PlacedStamp.Key"/>).</summary>
    public int Key;
    /// <summary>The hull isn't airtight while it is open.</summary>
    public bool IntoHull;
}
