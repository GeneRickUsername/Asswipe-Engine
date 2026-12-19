using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

public sealed class BlockZone
{
    public string Name = "Mid";
    /// <summary>Box centre in the rig's frame (m): +X left, +Y up, +Z forward.</summary>
    public Vector3 Center;
    public Vector3 HalfExtents = new(0.3f, 0.25f, 0.3f);
    /// <summary>Where the guarding hand's grip goes to cover the zone (rig frame).</summary>
    public Vector3 GuardHand;
    /// <summary>Direction the held weapon points (its +Z) while guarding here, rig frame: lay the blade across the zone.</summary>
    public Vector3 GuardForward = Vector3.UnitY;
    /// <summary>The weapon's +Y while guarding here (rig frame): which way the edge faces.</summary>
    public Vector3 GuardUp = Vector3.UnitZ;

    public bool Contains(Vector3 rigLocal, float margin = 0f)
    {
        Vector3 d = Vector3.Abs(rigLocal - Center);
        return d.X <= HalfExtents.X + margin && d.Y <= HalfExtents.Y + margin && d.Z <= HalfExtents.Z + margin;
    }
}

