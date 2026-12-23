using Asswipe.Shared.Data.Pipes;

namespace Asswipe.Shared.Events.Pipes;

/// <summary>Raised on a grid for each pipe part that changed. <see cref="Gone"/>: it was taken away.</summary>
public record struct PipeChangedEvent(PipePart Part, bool Gone);
