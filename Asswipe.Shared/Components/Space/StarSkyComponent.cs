namespace Asswipe.Shared.Components.Space;

/// <summary>The stars that every map has (<c>- type: StarSky</c>). The entity's rotation turns them.</summary>
public struct StarSkyComponent : IComponent
{
    public float Bright = 1f, Glint = 30f;

    public StarSkyComponent() { }
}
