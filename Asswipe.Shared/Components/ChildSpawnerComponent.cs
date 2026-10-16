using System.Numerics;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components;


public struct ChildSpawnerComponent : IComponent
{
    public List<ProtoId<ChildPrototype>> Children = new();
    public ChildSpawnerComponent() { }
}