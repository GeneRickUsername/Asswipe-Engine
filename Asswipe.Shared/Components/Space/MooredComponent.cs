namespace Asswipe.Shared.Components.Space;

/// <summary>Keeps a ship where it is, whatever pulls at it (beside its <see cref="ShipComponent"/>): one that is only looked at in the map editor.</summary>
[Asswipe.Shared.Network.NotReplicated]
public struct MooredComponent : IComponent;
