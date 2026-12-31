using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Data.Reactions;

namespace Asswipe.Shared.Events.Reactions;

/// <summary>
/// Raised on a grid while a reaction runs in a room, once a step, on whoever runs the bodies: single player, or each client
/// as the server tells it.
/// </summary>
/// <param name="Cell">Somewhere in the air it runs in.</param>
/// <param name="Seconds">How long it ran.</param>
public record struct ReactionEvent(SpillCell Cell, string Reaction, float Seconds, float Temperature, float Pressure);
