using Asswipe.Shared.Network;

namespace Asswipe.Shared.Combat;

public enum RollPurpose : byte { Pickpocket, ContestedGrab }

/// <summary>
/// Dice a client and the server both roll for one event, with nothing sent but the event: the random is made from the
/// server's seed, the time the event was stamped with, who and what it is about, and what is being rolled. Unlike a
/// fighter's own stream it doesn't depend on how many numbers were drawn before.
/// </summary>
public static class SharedRolls
{
    /// <param name="actor">Network id of who acts (for a contest, of who was first).</param>
    /// <param name="target">Network id of what it is about.</param>
    public static SharedRandom For(uint rollSeed, TimeSpan at, uint actor, uint target, RollPurpose purpose)
    {
        uint seed = SharedRandom.Hash(rollSeed, NetworkClock.ToStep(at));
        seed = SharedRandom.Hash(seed, actor);
        seed = SharedRandom.Hash(seed, target);
        return new SharedRandom(SharedRandom.Hash(seed, (uint)purpose) | 1u);
    }
}
