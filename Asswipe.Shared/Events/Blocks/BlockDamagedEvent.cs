using Asswipe.Shared.Data.Blocks;

namespace Asswipe.Shared.Events.Blocks;

/// <summary>Raised on a grid when a block has visibly more or less damage. A block that breaks raises <see cref="BlockChangedEvent"/> instead.</summary>
/// <param name="Integrity">How whole it is, 0..1.</param>
public record struct BlockDamagedEvent(BlockCell Cell, float Integrity);

/// <summary>Raised on a grid when a block broke into something less, and parts of it fly off.</summary>
/// <param name="Block">What it was.</param>
public record struct BlockShedEvent(BlockCell Cell, string Block);
