using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;

namespace Asswipe.Shared.Network;

/// <summary>Who is a ghost, and who may see or hear one. The server asks this before it sends anything a ghost does.</summary>
public static class GhostRules
{
    /// <summary>A logged-in player without a living body to be in.</summary>
    public static bool IsGhost(ClientSession session) => session.Account != null && IsGhost(session.PlayerEntity);

    /// <param name="body">What the player is in; <see cref="Entity.Null"/> when in nothing.</param>
    public static bool IsGhost(Entity body) => body == Entity.Null || !body.IsAlive() || body.Has<DeadComponent>();

    /// <summary>Ghosts perceive everyone; the living don't perceive ghosts.</summary>
    public static bool CanPerceive(bool observerIsGhost, bool subjectIsGhost) => observerIsGhost || !subjectIsGhost;
}
