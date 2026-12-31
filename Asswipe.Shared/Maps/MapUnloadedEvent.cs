using Asswipe.Shared.Systems.Maps;

namespace Asswipe.Shared.Maps;

/// <summary>Raised after <see cref="MapSystem"/> despawned the current map (before a new one loads, or on leaving it).</summary>
public readonly record struct MapUnloadedEvent(string MapId);

