using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Building;

/// <summary>Heating/welding tools raise thermal work events for craft construction and mending.</summary>
public sealed class TorchSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
}
