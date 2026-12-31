using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Hands;

/// <summary>The hand of an arm that is gone, not joined or without power drops what it has and takes nothing.</summary>
public sealed class UselessHandSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private LooseBodySystem _looseBodies = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60; // after LimbSystem

    private static readonly QueryDescription Armed = new QueryDescription().WithAll<HandsComponent>();
    private readonly List<Entity> _scratch = [];

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Armed, (Entity e, ref HandsComponent hands) =>
        {
            if (e.Has<LimbsComponent>() || hands.Hands?.Any(h => SkeletonHierarchy.IsAlive(h) && h.Has<UselessHandComponent>()) == true) _scratch.Add(e);
        });
        foreach (var body in _scratch)
        {
            var arms = body.Has<LimbsComponent>() ? body.Get<LimbsComponent>() : new LimbsComponent();
            foreach (var hand in HandsSystem.All(body))
            {
                if (!SkeletonHierarchy.IsAlive(hand) || !hand.Has<HandComponent>()) continue;
                bool useless = (hand.Get<HandComponent>().Left ? arms.ArmL : arms.ArmR).Works <= 0f;
                if (useless == hand.Has<UselessHandComponent>()) continue;
                if (useless)
                {
                    if (HandsSystem.Held(hand) is var held && held != Entity.Null && _hands.LetGo(body, held))
                    {
                        if (!_looseBodies.TryLoosen(held) && !held.Has<FloorItemComponent>())
                            AddComponent(held, new FloorItemComponent());
                    }
                    _hands.ReleaseHold(body, hand);
                    AddComponent(hand, new UselessHandComponent());
                }
                else RemoveComponent<UselessHandComponent>(hand);
            }
        }
    }
}
