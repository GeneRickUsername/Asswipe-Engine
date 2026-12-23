namespace Asswipe.Shared.Blocks;

/// <summary>Raised on a grid when liquid or powder ends up in a cell: out of a pipe, or from a reaction. Whoever keeps puddles takes it from here.</summary>
public record struct SpillEvent(BlockCell Cell, GasMix Litres);
