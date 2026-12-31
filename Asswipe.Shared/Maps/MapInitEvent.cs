namespace Asswipe.Shared.Maps;

/// <summary>
/// Raised on every entity of a map once all of them have spawned, by whoever runs the map (single player, the server);
/// the Map Editor doesn't raise it. Handle with <c>[Event] void On(Entity&lt;TComp&gt; ent, ref MapInitEvent ev)</c>.
/// </summary>
public record struct MapInitEvent(string MapId);
