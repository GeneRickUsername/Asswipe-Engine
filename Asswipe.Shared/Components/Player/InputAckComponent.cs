using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Player;

/// <summary>
/// Server-written: the last <see cref="Asswipe.Shared.Network.Messages.PlayerInputMessage.Sequence"/> applied to this
/// character. Replicated with its transform so the owning client can compare the server position with what it predicted
/// for that same input instead of with where it is now.
/// </summary>
public struct InputAckComponent : IComponent
{
    /// <summary>Last input whose effects are in this tick's simulated state (set after the simulation ran).</summary>
    public uint Sequence;
    /// <summary>Last input received (applied to the intents, not yet simulated).</summary>
    public uint Received;
}

