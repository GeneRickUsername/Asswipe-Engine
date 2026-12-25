using System.Numerics;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// The server's word on what a character is doing at a machine, replicated on the character. It stays once added
/// (<see cref="MachineNetId"/> 0 = not operating), because removing a component is not replicated.
/// </summary>
public struct MachineUseComponent : IComponent
{
    public uint MachineNetId;
    public sbyte Grab, Hover;
    /// <summary>The control the other hand was left holding.</summary>
    public sbyte Held;
    /// <summary>The pedal under a foot.</summary>
    public sbyte Foot;
    public Vector2 Cursor;
    /// <summary>The newest <see cref="Asswipe.Shared.Network.Messages.MachineInputMessage"/> the server has acted on.</summary>
    public uint Ack;

    public MachineUseComponent() { Grab = Hover = Held = Foot = -1; }
}
