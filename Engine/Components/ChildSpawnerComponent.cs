using System.Numerics;
using Asswipe.Engine.Prototypes;
using Asswipe.Engine.YAML;

namespace Asswipe.Engine.Components;

public struct ChildSpawnData
{
    public ProtoId<EntityPrototype> PrototypeId { get; set; } = default;
    public Vector3 LocalPosition { get; set; } = Vector3.Zero;
    public Quaternion LocalRotation { get; set; } = Quaternion.Identity;
    public Vector3 LocalScale { get; set; } = Vector3.One;

    public ChildSpawnData() { }
}

public struct ChildSpawnerComponent : IComponent
{
    public List<ChildSpawnData> Children = new();
    public ChildSpawnerComponent() { }
}