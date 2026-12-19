using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Shared.Movement;

/// <summary>Despawns rig parts orphaned by <see cref="CharacterRigSystem.OnCharacterDeleted"/> early in the tick.</summary>
public sealed class CharacterRigCleanupSystem : EntitySystem
{
    [Dependency] private CharacterRigSystem _rigs = default!;
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -300;
    public override void Update(float deltaTime) => _rigs.FlushDespawns();
}

