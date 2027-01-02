namespace Asswipe.Shared.Components.Ground;

/// <summary>One plant that was put down by hand. Scattered plants are no entities, see <see cref="Asswipe.Shared.Data.Ground.PlanetFoliage"/>.</summary>
public struct PlantComponent : IComponent
{
    /// <summary>The id of a <see cref="Asswipe.Shared.Prototypes.Nature.FoliageSpeciesPrototype"/>.</summary>
    public string Species = string.Empty;

    public PlantComponent() { }
}
