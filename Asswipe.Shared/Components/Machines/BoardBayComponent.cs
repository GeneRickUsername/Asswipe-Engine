using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// Where a machine's logic board sits (<c>- type: BoardBay</c>), like a tape in a cassette player: a shallow box behind a
/// screwed-on cover, with the hooks its doodads' wires hang from and a mount that tilts open to free the board.
/// Sizes and rules are in <see cref="Asswipe.Shared.Machines.BoardBays"/>. See machine-interaction/DESIGN.md section 28.
/// </summary>
public struct BoardBayComponent : IComponent
{
    /// <summary>Middle of the bay's back and the way it faces, in the machine's space (m).</summary>
    public Vector3 Center, Normal;
    /// <summary>The way its top points, in the machine's space. Zero: as near to the machine's own up as it can.</summary>
    public Vector3 Up;
    /// <summary>
    /// Which <see cref="PanelSocket"/> of the machine's model it is in, by name; left out, the first. The socket says where it is,
    /// and <see cref="Center"/> and <see cref="Normal"/> only count for a model without any.
    /// </summary>
    public string Socket;
    /// <summary>How far in front of the bay (m) a loose cover or board starts falling: clear of the machine's collision.</summary>
    public float Eject;

    /// <summary>The hook that tells the board how whole the machine is (<see cref="Asswipe.Shared.Components.Cars.BoltedComponent.Integrity"/>), and its level as good as new. Empty: it has none.</summary>
    public string IntegrityHook;
    public float IntegrityFull;

    // State. All zero = closed, with the board locked in.
    /// <summary>One bit for each screw that is out.</summary>
    [YamlIgnore] public int ScrewsOut;
    [YamlIgnore] public bool CoverOff, BoardOut;
    /// <summary>Which end the mount is at, for clients of a server: they swing <see cref="Mount"/> there.</summary>
    [YamlIgnore] public bool MountOpen;
    // Properties, not fields: replication sends every public field, and on the way each side moves these by itself.
    /// <summary>The mount: 0 = shut, holding the board and connecting it to the hooks; 1 = tilted open, letting it go.</summary>
    [YamlIgnore] public float Mount { get; set; }
    /// <summary>How far a crowbar has worked the board out (0 to 1).</summary>
    [YamlIgnore] public float Pry { get; set; }

    public BoardBayComponent()
    {
        Normal = Vector3.UnitZ;
        Socket = string.Empty;
        Eject = 0.3f;
        IntegrityHook = "integrity";
        IntegrityFull = 3f;
    }
}
