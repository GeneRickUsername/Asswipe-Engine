namespace Asswipe.Shared.Events.Terrain;

/// <summary>
/// Emitted on a Quadtree entity when its children are merged back into it.
/// </summary>
public readonly record struct QuadtreeMergeEvent(Entity Entity);

