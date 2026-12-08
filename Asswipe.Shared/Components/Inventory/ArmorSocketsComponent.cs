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

/// <summary>An armor socket on a body's skeleton (see <see cref="ArmorSocketsComponent"/>).</summary>
public sealed class ArmorSocket
{
    public string Name = "Socket";
    public string Bone = "chest";
    /// <summary>Offset from the bone, in the bone's frame (m).</summary>
    public Vector3 Offset;
    /// <summary>Socket (piece) frame relative to the bone's frame.</summary>
    public Quaternion Rotation = Quaternion.Identity;
    /// <summary>
    /// Size of this body at the socket relative to the reference pieces are authored at (1 = reference): scales a worn
    /// piece's model, panel positions and sizes and container slot positions, per axis of the socket frame.
    /// </summary>
    public Vector3 Scale = Vector3.One;

    public Quaternion SafeRotation => Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(Rotation) : Quaternion.Identity;

    /// <summary><see cref="Scale"/> with each axis kept positive and at least 1%; a zero vector (unset) is 1.</summary>
    public Vector3 SafeScale => SafeScaleOf(Scale);

    public static Vector3 SafeScaleOf(Vector3 s) =>
        s == Vector3.Zero || !float.IsFinite(s.X + s.Y + s.Z) ? Vector3.One : Vector3.Max(Vector3.Abs(s), new Vector3(0.01f));

    public ArmorSocket Clone() => new() { Name = Name, Bone = Bone, Offset = Offset, Rotation = Rotation, Scale = Scale };
}
