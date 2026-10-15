using System.Numerics;
using Asswipe.Engine.Prototypes;
using Asswipe.Engine.YAML;

namespace Asswipe.Engine.Components;


public struct ChildSpawnerComponent : IComponent
{
    public List<ProtoId<ChildPrototype>> Children = new();
    public ChildSpawnerComponent() { }
}