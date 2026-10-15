namespace Asswipe.Engine.Events.Terrain;

/// <summary>
/// Emitted on a Quadtree entity when it splits into 4 children.
/// </summary>
public struct QuadtreeSplitEvent;

/// <summary>
/// Emitted on a Quadtree entity when its children are merged back into it.
/// </summary>
public struct QuadtreeMergeEvent;