using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Ground;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Client.Systems.Ground;

/// <summary>Draws the plants that were put down by hand, through <see cref="FoliageRenderSystem"/>, right before it.</summary>
public sealed class PlantSystem : EntitySystem
{
    [Dependency] private FoliageRenderSystem _foliage = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    private static readonly QueryDescription Plants = new QueryDescription().WithAll<PlantComponent, TransformComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    public override int Order => -15;

    public override void Update(float deltaTime)
    {
        int camera = _spaces.SlotAt(Context.RenderFrameContext.Eye);
        Core.World.Query(in Plants, (ref PlantComponent plant, ref TransformComponent transform) =>
        {
            var (at, turn) = (transform.WorldMatrix.GetTranslation(), transform.Rotation);
            int slot = _spaces.SlotAt(at);
            if (slot != camera)
            {
                if (!_ships.Between(slot, camera, out var pose)) return;
                (at, turn) = (pose.Of(at), Quaternion.Normalize(pose.TurnFloat * turn));
            }
            _foliage.Show(plant.Species, at, turn, transform.Scale.Y);
        });
    }
}
