using System.Numerics;

namespace Asswipe.Shared.Data.Spills;

/// <summary>A point on a surface as its <see cref="SpillMap"/> sees it. <paramref name="At"/> is from the cell's corner.</summary>
public readonly record struct SpillPlace(SpillMap Map, SpillCell Cell, Vector3 At, Vector3 Normal);
