using System.Numerics;
using Asswipe.Shared.Data.Blocks;

namespace Asswipe.Shared.Data.Spills;

/// <summary>A point on a surface as its <see cref="SpillMap"/> sees it. <paramref name="At"/> is from the cell's corner.</summary>
public readonly record struct SpillPlace(SpillMap Map, BlockCell Cell, Vector3 At, Vector3 Normal);
