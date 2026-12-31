using System.Numerics;
using Arch.Core;
using Silk.NET.Maths;

namespace Asswipe.Shared.Events.Interaction;

/// <summary>
/// Raised on an entity when the player Alt-clicks (or hovers in inspect mode) on it.
/// Systems that own interactive components (machines, chairs, loose draggable props, etc.)
/// subscribe with <c>[Event]</c> and set <see cref="Handled"/> and <see cref="Result"/>.
/// </summary>
public struct AltClickEvent
{
    public Entity Actor;
    public Entity Target;
    public Entity Tool;
    public Vector3D<double> HitPoint;
    public Vector3D<double> RayOrigin;
    public Vector3 RayDir;
    /// <summary>True on an actual Alt-click; false when merely hovering/inspecting.</summary>
    public bool Click;
    /// <summary>True when the cursor specifically targeted a machine's BoardBay rather than its control panel.</summary>
    public bool BoardBay;
    /// <summary>True when the target was picked as a loose/unbolted draggable prop.</summary>
    public bool LooseDrag;
    /// <summary>Set to true by the handler that claims this Alt-click.</summary>
    public bool Handled;
    /// <summary>Human-readable outcome appended to the Alt-click hover/action label.</summary>
    public string? Result;
}
