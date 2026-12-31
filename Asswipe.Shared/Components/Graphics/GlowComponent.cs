namespace Asswipe.Shared.Components.Graphics;

/// <summary>The whole thing shines in its own colours: a lamp's bulb, a screen, hot metal. It lights what is round it through the bounced light.</summary>
public struct GlowComponent : IComponent
{
    /// <summary>How many times its own colour it gives off, up to 64. A white wall in a well lit room is around 2, and from 4 on it blooms.</summary>
    public float Strength;
}
