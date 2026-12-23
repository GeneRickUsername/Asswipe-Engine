namespace Asswipe.Shared.Components.Graphics;

/// <summary>Hot air rises from here and bends the light that comes through it: over a fire, an engine or a hot pipe.</summary>
public struct HotAirComponent : IComponent
{
    /// <summary>How wide it is, and how far it rises (m).</summary>
    public float Radius, Rise;
    /// <summary>1: as over a camp fire.</summary>
    public float Strength;
}
