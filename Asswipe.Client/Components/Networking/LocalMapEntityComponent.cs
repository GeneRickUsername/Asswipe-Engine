namespace Asswipe.Client.Components.Networking;

/// <summary>
/// Marks an entity the client spawned from its own copy of the map in standalone mode. When a server starts replicating,
/// it sends the same map entities (with NetIds), so the local copies are despawned to keep one of each.
/// </summary>
public struct LocalMapEntityComponent : IComponent { }
