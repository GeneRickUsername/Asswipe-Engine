using System.Numerics;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Components.Maps;

public enum MapObjectKind : byte
{
    Brush = 0,
    Lane,
    Zone,
    Spawn,
    Prop,
    Entity,
    /// <summary>A character spawned at a spawn point (enemies at load, the player).</summary>
    Spawned
}

