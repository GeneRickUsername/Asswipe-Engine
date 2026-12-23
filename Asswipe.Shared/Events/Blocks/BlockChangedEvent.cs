using Asswipe.Shared.Data.Blocks;

namespace Asswipe.Shared.Events.Blocks;

/// <summary>Raised on a grid after one of its cells changed.</summary>
public record struct BlockChangedEvent(BlockCell Cell, Block Before, Block After);
