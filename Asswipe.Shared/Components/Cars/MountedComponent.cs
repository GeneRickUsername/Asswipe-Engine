using System.Numerics;
using Asswipe.Shared.Network;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Cars;

/// <summary>Where a harmed chair or machine stood while it was whole. Mending brings it back there. Only whoever decides knows.</summary>
[NotReplicated]
public struct MountedComponent : IComponent
{
    /// <summary>The blocks it stood on, if that was a car, and where on them.</summary>
    [YamlIgnore] public Entity Grid = Entity.Null;
    [YamlIgnore] public Vector3 On;
    /// <summary>Otherwise the space, and where in it.</summary>
    [YamlIgnore] public int Slot;
    [YamlIgnore] public Vector3D<double> Position;
    /// <summary>How it was turned, against its blocks or in its space.</summary>
    [YamlIgnore] public Quaternion Rotation;

    public MountedComponent() { }
}
