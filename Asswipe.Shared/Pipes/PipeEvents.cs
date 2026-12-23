using Asswipe.Shared.Blocks;

namespace Asswipe.Shared.Pipes;

/// <summary>Raised on a grid for each pipe part that changed. <see cref="Gone"/>: it was taken away.</summary>
public record struct PipeChangedEvent(PipePart Part, bool Gone);

/// <summary>Raised on a grid when liquid or powder runs out of its pipes into a cell. Whoever keeps puddles takes it from here.</summary>
public record struct PipeSpillEvent(BlockCell Cell, GasMix Litres);
