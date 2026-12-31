namespace Asswipe.Shared.Components.Building;

/// <summary>On an item: something to build with, and how many of it are in the stack (<c>- type: Material</c> is a look, this is <c>- type: BuildMaterial</c>).</summary>
public struct BuildMaterialComponent : IComponent
{
    /// <summary>A <see cref="Prototypes.Building.BuildMaterialPrototype"/>.</summary>
    public string Material = string.Empty;
    public int Count = 1;

    public BuildMaterialComponent() { }
}
