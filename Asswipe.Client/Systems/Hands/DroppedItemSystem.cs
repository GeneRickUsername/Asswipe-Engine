using System.Numerics;
using Asswipe.Shared.Engine;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Events.Physics;
using Asswipe.Shared.Systems.Gravity;

namespace Asswipe.Client.Systems.Hands;

public sealed class DroppedItemSystem : EntitySystem
{
    [Dependency] private GravitySystem _gravity = default!;

    private readonly QueryDescription _query = new QueryDescription().WithAll<FloorItemComponent, TransformComponent>();
    private readonly List<(Entity Item, ItemLandedEvent Landed)> _landed = [];

    public override void Update(float deltaTime)
    {
        Core.World.Query(in _query, (Entity item, ref FloorItemComponent floor, ref TransformComponent transform) =>
        {
            if (item.Has<ParentComponent>()) return;
            // Any floor item spawned/detached with default FloorItemComponent (e.g. fumble, disarm, severed arm) gets a real gravity landing
            // so dropped weapons can never stay stranded floating in mid-air.
            if (!floor.Falling && floor.To.Up.LengthSquared() < 0.5f)
            {
                var landing = _gravity.Land(transform.Position);
                floor.To = landing;
                floor.Gravity = floor.Gravity > 0.01 ? floor.Gravity : 9.81;
                floor.Falling = landing.Above(transform.Position) > 0.04;
                if (!floor.Falling)
                {
                    transform.Position = landing.Rest;
                    transform.WorldMatrix = transform.LocalMatrix;
                    return;
                }
            }
            if (!floor.Falling) return;
            double pull = floor.Gravity * _gravity.At(transform.Position).Length();
            double down = (floor.Speed + pull * deltaTime * 0.5) * deltaTime, above = floor.To.Above(transform.Position);
            floor.Speed += pull * deltaTime;
            floor.Falling = floor.Speed < 0.0 || above > down;
            transform.Position = floor.Falling ? transform.Position - floor.To.Up.ToDouble() * down + floor.Along * deltaTime : floor.To.Rest;

            if (floor.HasRestRotation)
            {
                if (floor.Falling)
                {
                    if (floor.TumbleSpeed > 1e-3f && floor.TumbleAxis.LengthSquared() > 1e-4f)
                    {
                        var spin = Quaternion.CreateFromAxisAngle(Vector3.Normalize(floor.TumbleAxis), floor.TumbleSpeed * deltaTime);
                        transform.Rotation = Quaternion.Normalize(Quaternion.Concatenate(transform.Rotation, spin));
                        floor.TumbleSpeed *= MathF.Exp(-4.5f * deltaTime);
                    }
                    float settle = 1f - MathF.Exp(-7.5f * deltaTime);
                    transform.Rotation = Quaternion.Slerp(transform.Rotation, floor.RestRotation, settle);
                }
                else
                {
                    transform.Rotation = floor.RestRotation;
                }
            }

            transform.WorldMatrix = transform.LocalMatrix;
            if (!floor.Falling) _landed.Add((item, new ItemLandedEvent(floor.To.Up, (float)floor.Speed)));
        });
        foreach (var (item, landed) in _landed)
        {
            var ev = landed;
            EventBus.Raise(item, ref ev);
        }
        _landed.Clear();
    }
}
