using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Asswipe.Shared.Systems;

namespace Asswipe.Client.Systems.Inventory.CloseLook;

/// <summary>Has the body of someone who looks at an item in hand stand still. A move key, a jump or a roll ends the look.</summary>
public sealed class CloseLookBodySystem : EntitySystem
{
    [Dependency] private CloseLookSystem _looks = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -73; // like BoardWorkerSystem

    /// <summary>How fast the eyes follow the head (a share of the way, each second): its small sway doesn't shake the view.</summary>
    private const float Follow = 8f;

    private static readonly QueryDescription Lookers = new QueryDescription().WithAll<LookingCloselyComponent, CombatMovementComponent, CharacterRigComponent>();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Lookers, (Entity e, ref LookingCloselyComponent looking) => { if (!looking.Leaving) _scratch.Add(e); });
        foreach (var e in _scratch)
            if (!Stand(e, deltaTime)) _looks.Stop(e);
    }

    private static bool Stand(Entity e, float dt)
    {
        ref var looking = ref e.Get<LookingCloselyComponent>();
        ref var intent = ref e.Get<CombatMovementComponent>().Intent;
        bool keys = intent.Move != Vector2.Zero;
        if (intent.Jump || intent.Roll || keys && looking.KeysUp) return false;
        looking.KeysUp |= !keys;
        MachineInteractionSystem.Hold(e);
        intent.FaceLook = true;
        looking.Eyes = Vector3.Lerp(looking.Eyes, CloseLookView.EyesOf(e, e.Get<CharacterRigComponent>()), 1f - MathF.Exp(-Follow * dt));
        return true;
    }
}
