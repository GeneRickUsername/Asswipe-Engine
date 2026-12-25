using System.Numerics;
using Asswipe.Shared.Components;
using Asswipe.Shared.Machines;

namespace Asswipe.Client.Components.UI;

/// <summary>On a widget root: it is laid out on a canvas of its own and drawn in the world instead of flat over the picture.</summary>
public struct WorldPanelComponent : IComponent
{
    /// <summary>The canvas (px), and how big that is in the world (m).</summary>
    public Vector2 Pixels, Size;
    /// <summary>The panel's middle, and the ways it faces.</summary>
    public BoardFrame At;
    /// <summary>The mouse can click it.</summary>
    public bool Clickable;
    /// <summary>Nothing in the world hides it.</summary>
    public bool InFront;
}
