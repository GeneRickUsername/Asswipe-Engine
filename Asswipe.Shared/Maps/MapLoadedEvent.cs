using Asswipe.Shared.Systems.Maps;

namespace Asswipe.Shared.Maps;

/// <summary>Raised after <see cref="MapSystem"/> instantiated a map (client and server).</summary>
public readonly record struct MapLoadedEvent(string MapId, MapDocument Document);

