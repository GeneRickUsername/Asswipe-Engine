namespace Asswipe.Shared.Components.Space;

/// <summary>
/// A place of its own (<c>- type: Space</c>), on the settings entity of the map that fills it. Its entity stands in the middle of
/// the space. See <see cref="Asswipe.Shared.Data.Space.SpaceMap"/>.
/// </summary>
public struct SpaceComponent : IComponent
{
    /// <summary>Where it lies. 0 is the map everyone starts in.</summary>
    public int Slot;
}
