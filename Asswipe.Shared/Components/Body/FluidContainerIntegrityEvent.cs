using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>
/// Raised by FluidSystem on a container's <see cref="FluidContainer.Attached"/> entity each tick: handlers lower
/// <see cref="Integrity"/> by how damaged the thing holding the container is (an organ: its function).
/// </summary>
public record struct FluidContainerIntegrityEvent(FluidContainer Container)
{
    public float Integrity = 1f;
}

