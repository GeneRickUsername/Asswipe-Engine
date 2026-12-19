using System.Numerics;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>
/// Armor sockets of a body (<c>- type: ArmorSockets</c> on a character prototype such as PlayerEntity): named places on
/// its skeleton where armor pieces are worn. Authored in Editor Selector > Inventory Editor ("Save sockets").
///
/// <para>Standardized fit: every armor piece is authored in the frame of the socket it is made for, at a shared reference
/// size (a helmet's panels and model sit around the Head socket's origin, +Y up, +Z forward, scale 1). A body's socket
/// says where that frame is on this body (bone + offset + rotation) and how big the body is there
/// (<see cref="ArmorSocket.Scale"/>). Wearing a piece puts the piece frame on the socket and scales the piece's model,
/// panels and container slots by the socket's scale, so any piece made for a socket seats on any body that has it.</para>
///
/// Kits (InventoryPrototype) only name the socket each piece goes in; the sockets themselves belong to the body.
/// </summary>
public struct ArmorSocketsComponent : IComponent
{
    public List<ArmorSocket> Sockets;

    public ArmorSocketsComponent()
    {
        Sockets = new List<ArmorSocket>();
    }

    public readonly ArmorSocket? Find(string name) =>
        Sockets?.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));
}


