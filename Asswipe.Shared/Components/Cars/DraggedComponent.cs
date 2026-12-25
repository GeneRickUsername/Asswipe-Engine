using System.Numerics;
using Asswipe.Shared.Network;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Cars;

/// <summary>Someone slides this loose chair or machine around. Only whoever decides knows. See DragSystem.</summary>
[NotReplicated]
public struct DraggedComponent : IComponent
{
    [YamlIgnore] public Entity By = Entity.Null;
    /// <summary>Where they have hold of it, in its own coordinates.</summary>
    [YamlIgnore] public Vector3 Grab;
    /// <summary>Where they want that to be, from their feet in the axes of their space.</summary>
    [YamlIgnore] public Vector3 To;
    /// <summary>Seconds since they last said so.</summary>
    [YamlIgnore] public float Silent;

    public DraggedComponent() { }
}
