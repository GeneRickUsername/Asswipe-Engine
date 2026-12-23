using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// A machine people build themselves (<c>- type: MachineShell</c>): a closed box with a front that holes are sawn into for
/// buttons, levers and lamps, and a place low in that front for a <see cref="BoardBayComponent"/>.
/// See machine-interaction/DESIGN.md section 29.
/// </summary>
public struct MachineShellComponent : IComponent
{
    /// <summary>The box, in the machine's space (m).</summary>
    public Vector3 Min = new(-0.5f, 0f, -0.5f), Max = new(0.5f, 1f, 0.5f);
    /// <summary>The part of the front holes can go in: its corners, seen from the machine's own space.</summary>
    public Vector2 PanelMin = new(-0.44f, 0.68f), PanelMax = new(0.44f, 0.94f);
    /// <summary>Middle of the bay's back once a mount is in.</summary>
    public Vector3 Bay = new(0f, 0.32f, 0.501f);
    /// <summary>How far apart (m) holes have to be.</summary>
    public float Apart = 0.13f;

    /// <summary>Holes and what is in them. One that is emptied keeps its place in the list, so the rest keep their numbers.</summary>
    [YamlIgnore] public List<MachineFitting> Fittings = new();

    public MachineShellComponent() { }
}

public enum FittingState : byte
{
    /// <summary>An empty hole.</summary>
    Hole,
    /// <summary>Something is in it, but not screwed down.</summary>
    Loose,
    /// <summary>It is part of the machine, and has a hook in the bay.</summary>
    Fixed,
}

/// <summary>One hole in a <see cref="MachineShellComponent"/>.</summary>
public struct MachineFitting
{
    public Vector2 At;
    public FittingState State;
    /// <summary>The item that is in it (<see cref="DoodadItemComponent"/>).</summary>
    public string Item;
}
