using Asswipe.Shared.Engine;
using Asswipe.Shared.Movement;

namespace Asswipe.Shared.Systems.Movement;

/// <summary>Despawns rig parts orphaned by <see cref="CharacterRigSystem.OnCharacterDeleted"/> early in the tick.</summary>
public sealed class CharacterRigCleanupSystem : EntitySystem
{
    [Dependency] private CharacterRigSystem _rigs = default!;
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -300;
    public override void Update(float deltaTime) => _rigs.FlushDespawns();
}

