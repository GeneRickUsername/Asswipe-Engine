using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Events.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>The result of an opposed ability contest.</summary>
public readonly record struct ContestResult(int ActorRoll, int DefenderRoll)
{
    /// <summary>The actor rolled higher (the defender wins ties).</summary>
    public bool ActorWins => ActorRoll > DefenderRoll;
    /// <summary>How far ahead the winner is (0 on a tie): what is applied to the loser.</summary>
    public int Margin => Math.Abs(ActorRoll - DefenderRoll);
}

