using System.Numerics;

namespace Asswipe.Shared.Editor;

public enum SnapPortalKind : byte
{
    Solid = 0,
    OpenPassage = 1,
    SealedDoor = 2,
    PipePort = 3,
    PowerPort = 4
}

/// <summary>Typed continuous attachment socket on a craft/vehicle/station part at any local position, normal, and up vector.</summary>
public sealed class SnapSocketDef
{
    public string Name = "port";
    public Vector3 LocalPosition;
    public Vector3 LocalNormal = Vector3.UnitZ;
    public Vector3 LocalUp = Vector3.UnitY;
    public SnapPortalKind Portal = SnapPortalKind.Solid;
    public string Tag = "hull";
}
