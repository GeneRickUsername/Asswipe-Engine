using System.Numerics;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Components.Maps;

/// <summary>A spawn point (<c>spawns:</c> entry) at the entity's Transform; yaw is the Transform's rotation.</summary>
public struct SpawnPointComponent : IComponent
{
    public SpawnKind Kind;
    public int Team;
    public string Prototype;
    public string SpawnId;

    public SpawnPointComponent() { Kind = SpawnKind.Player; Team = 0; Prototype = string.Empty; SpawnId = string.Empty; }
}

