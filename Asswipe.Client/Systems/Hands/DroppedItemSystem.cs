using Asswipe.Shared.Engine;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;

namespace Asswipe.Client.Systems.Hands;

public sealed class DroppedItemSystem : EntitySystem
{
    private readonly QueryDescription _query = new QueryDescription().WithAll<FloorItemComponent, TransformComponent>();

    public override void Update(float deltaTime)
    {
        Core.World.Query(in _query, (Entity item, ref FloorItemComponent floor, ref TransformComponent transform) =>
        {
            if (!floor.Falling || item.Has<ParentComponent>()) return;
            double dy = (floor.Speed + floor.Gravity * deltaTime * 0.5) * deltaTime;
            floor.Speed += floor.Gravity * deltaTime;
            transform.Position.Y = Math.Max(floor.Ground, transform.Position.Y - dy);
            floor.Falling = transform.Position.Y > floor.Ground;
            transform.WorldMatrix = transform.LocalMatrix;
        });
    }
}
