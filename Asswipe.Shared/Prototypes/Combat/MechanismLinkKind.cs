namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>What one <see cref="MechanismLink"/> does between two parts.</summary>
public enum MechanismLinkKind : byte
{
    /// <summary>A sear: holds <c>part</c> at <c>at</c> until <c>by</c> has gone <c>release</c> (or come back under it, with <c>below</c>).</summary>
    Catch = 0,
    /// <summary><c>part</c> shoves <c>by</c> along once it has gone <c>at</c>, <c>ratio</c> metres for each of its own, until it slips off at <c>release</c>.</summary>
    Push,
    /// <summary><c>part</c> arriving home at <c>speed</c> or more hits the primer.</summary>
    Strike,
    /// <summary>A shot drives <c>part</c> back: <c>impulse</c> spread over <c>seconds</c>, <c>delay</c> after the primer.</summary>
    Drive,
    /// <summary><c>part</c> going back past <c>at</c> throws out what is in the chamber.</summary>
    Eject,
    /// <summary><c>part</c> coming forward past <c>at</c> pushes the next round into the chamber.</summary>
    Feed,
    /// <summary>With an empty magazine in, <c>part</c> is held at <c>at</c> when it has gone past it.</summary>
    HoldOpen,
    /// <summary>A cylinder: <c>by</c> going from <c>at</c> to <c>release</c> turns <c>part</c> on to its next chamber.</summary>
    Index,
    /// <summary><c>part</c> grabs and pulls <c>by</c> along once it passes <c>at</c> (bidirectional coupling until <c>release</c> or <c>clearY</c>).</summary>
    Pull,
    /// <summary>2D clearance: <c>part</c> moving past <c>at</c> shifts <c>by</c> sideways/vertically along its 2nd axis (<c>Y</c>) so parts can slide out of each other's way.</summary>
    ShiftY,
}
