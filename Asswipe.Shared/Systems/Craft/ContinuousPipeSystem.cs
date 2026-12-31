using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Craft;

/// <summary>Advances continuous 3D point-to-point fluid/gas/powder pipe networks (<see cref="ContinuousPipeGraphComponent"/>).</summary>
public sealed class ContinuousPipeSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -45;

    private static readonly QueryDescription Pipes = new QueryDescription().WithAll<ContinuousPipeGraphComponent>();

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        Core.World.Query(in Pipes, (ref ContinuousPipeGraphComponent pg) =>
        {
            pg.Graph?.StepFlow(deltaTime);
        });
    }
}
