using Asswipe.Shared.Engine;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Systems.Gravity;

namespace Asswipe.Client.Systems.Hands;

public sealed class DroppedItemSystem : EntitySystem
{
    [Dependency] private GravitySystem _gravity = default!;

    private readonly QueryDescription _query = new QueryDescription().WithAll<FloorItemComponent, TransformComponent>();

    public override void Update(float deltaTime)
    {
        Core.World.Query(in _query, (Entity item, ref FloorItemComponent floor, ref TransformComponent transform) =>
        {
            if (!floor.Falling || item.Has<ParentComponent>()) return;
            double pull = floor.Gravity * _gravity.At(transform.Position).Length();
            double down = (floor.Speed + pull * deltaTime * 0.5) * deltaTime, above = floor.To.Above(transform.Position);
            floor.Speed += pull * deltaTime;
            floor.Falling = above > down;
            transform.Position = floor.Falling ? transform.Position - floor.To.Up.ToDouble() * down : floor.To.Rest;
            transform.WorldMatrix = transform.LocalMatrix;
        });
    }
}
