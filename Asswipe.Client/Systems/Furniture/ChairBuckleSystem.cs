using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Furniture;
using Asswipe.Systems.Physics;

namespace Asswipe.Client.Systems.Furniture;

/// <summary>
/// Whoever sits in a chair with a belt is buckled to it: knocked out or dead, the hips stay on the seat and the rest hangs from them. One that
/// comes round sits up again where it is.
/// </summary>
public sealed class ChairBuckleSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Physics;
    public override int Order => -11; // before RagdollSystem builds the bodies

    private static readonly QueryDescription Ragdolls = new QueryDescription().WithAll<RagdollComponent>();

    [Dependency] private RagdollSystem _ragdolls = default!;

    public override void Update(float deltaTime) =>
        Core.World.Query(in Ragdolls, (Entity e, ref RagdollComponent r) => r.HoldRoot = Chairs.Buckled(e));

    /// <summary>One frame of a body knocked down in its chair (GetUpSystem.StepDown does it on the floor). There is nothing to get up
    /// from, so it only waits until it has its wits back.</summary>
    /// <remarks>Do not use <paramref name="reaction"/> or <paramref name="ragdoll"/> after this returns.</remarks>
    public void StepDown(Entity entity, ref HitReactionComponent reaction, ref RagdollComponent ragdoll, float dt)
    {
        ragdoll.Muscle = MathF.Min(ragdoll.Muscle, GetUpSystem.Config(entity).DownRestingMuscle);
        if (reaction.HeldDown) reaction.DownTime = 0f;
        else if (reaction.DownTime >= reaction.GetUpDelay) SitUp(entity, ref reaction, GetUpSystem.Config(entity).RecoverySeconds);
    }

    /// <summary>Out of a ragdoll it went into on purpose.</summary>
    /// <remarks>Do not use <paramref name="reaction"/> after this returns.</remarks>
    public void SitUpFromLimp(Entity entity, ref HitReactionComponent reaction)
    {
        reaction.SelfRagdoll = false;
        if (!reaction.HeldDown) SitUp(entity, ref reaction, GetUpSystem.Config(entity).LimpRecoverySeconds);
    }

    private void SitUp(Entity entity, ref HitReactionComponent reaction, float seconds)
    {
        reaction.KnockedDown = reaction.SelfRagdoll = false;
        reaction.StillTime = 0f;
        float muscle = reaction.RestoreMuscle, balance = reaction.RestoreBalance, match = reaction.RestorePoseMatch;
        _ragdolls.ExitRagdoll(entity, seconds); // may restructure the entity
        ref var ragdoll = ref entity.Get<RagdollComponent>();
        (ragdoll.Muscle, ragdoll.Balance, ragdoll.PoseMatch) = (muscle, balance, match);
    }
}
