using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Components.Maps;

/// <summary>A spawn point at the entity's Transform; yaw is the Transform's rotation.</summary>
public struct SpawnPointComponent : IComponent
{
    public SpawnKind Kind;
    public int Team;
    /// <summary>Entity prototype spawned here. Empty: the game mode's default (players: PlayerCharacter).</summary>
    public string Prototype;

    public SpawnPointComponent() { Kind = SpawnKind.Player; Team = 0; Prototype = string.Empty; }
}
