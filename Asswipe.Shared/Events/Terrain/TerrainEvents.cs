namespace Asswipe.Shared.Events.Terrain;

/// <summary>
/// Emitted on a Quadtree entity when it splits into 4 children.
/// </summary>
public readonly record struct QuadtreeSplitEvent(Entity Entity);

/// <summary>
/// Emitted on a Quadtree entity when its children are merged back into it.
/// </summary>
public readonly record struct QuadtreeMergeEvent(Entity Entity);