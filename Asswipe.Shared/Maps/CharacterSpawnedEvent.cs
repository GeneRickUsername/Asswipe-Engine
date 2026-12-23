using System.Numerics;
using Asswipe.Shared.Systems.Maps;

namespace Asswipe.Shared.Maps;

/// <summary>
/// Raised by <see cref="MapSystem.SpawnCharacter(string, Vector3, float, bool, string?)"/> once a character is placed:
/// the single-player player, map enemy / item spawns and the server's players all come through it. The client's
/// InventorySystem dresses a character with a <c>LoadKit</c> component from it.
/// </summary>
public readonly record struct CharacterSpawnedEvent(Entity Entity, string Prototype, bool PlayerControlled);

