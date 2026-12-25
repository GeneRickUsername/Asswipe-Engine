using System.Numerics;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Machines;

/// <summary>On a character while it operates a machine (added on entering, removed on leaving).</summary>
[NotReplicated]
public struct MachineOperatorComponent : IComponent
{
    public Entity Machine;
    /// <summary>Where the cursor is on the panel: metres right and up from its middle.</summary>
    public Vector2 Cursor;
    /// <summary>The control under the cursor and the one held, or <see cref="Entity.Null"/>.</summary>
    public Entity Hover, Grab;
    /// <summary>The cursor and the control's value when it was taken hold of, so nothing jumps.</summary>
    public Vector2 GrabCursor;
    public float GrabValue;
    /// <summary>Turning a knob: the cursor's last angle about it (degrees) and the turn so far.</summary>
    public float GrabAngle, GrabTurn;
    /// <summary>The control another hand was left holding when the active hand was switched, and that hand.</summary>
    public Entity Held, HeldHand;

    /// <summary>The pedal a foot is on (<see cref="PedalComponent"/>).</summary>
    public Entity Foot;

    /// <summary>The keys to walk to the sides, and ahead and back, have been up since the machine last used them (or since it began), so
    /// pressing one means to leave (<see cref="Asswipe.Shared.Machines.MachineKeys"/>).</summary>
    public bool SideUp, AheadUp;

    /// <summary>They look around as usual, zoomed out, while a hand keeps holding a control, with or without the button (<see cref="Asswipe.Shared.Machines.MachineKeys"/>).</summary>
    public bool Away;

    public MachineOperatorComponent() { Hover = Entity.Null; Grab = Entity.Null; Held = Entity.Null; HeldHand = Entity.Null; Foot = Entity.Null; }
}
