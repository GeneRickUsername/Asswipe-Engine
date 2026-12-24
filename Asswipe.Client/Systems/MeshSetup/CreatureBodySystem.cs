using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.MeshSetup;

/// <summary>Makes creatures out of their parts, and gives each one in the world the hit shapes, layers and organs that its parts bring.</summary>
public sealed class CreatureBodySystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;

    private readonly Dictionary<string, CreatureBody> _bodies = new(StringComparer.Ordinal);

    public override void RegisterSystem() { }
    public override void Update(float deltaTime) { }

    /// <summary>Joins a creature. Its hit shapes get the name of its mesh path.</summary>
    public MeshData Make(string id)
    {
        var creature = Proto.TryIndex<CreaturePrototype>(id) ?? throw new InvalidOperationException($"There is no creature '{id}'.");
        var mesh = CreatureMesh.Build(creature, Proto, path => _meshes.ReadFile(path), out var sources);
        var body = CreatureBody.Of(CreatureMesh.Prefix + id, mesh, sources, part => Proto.TryIndex<CreaturePartPrototype>(part));
        Proto.RegisterDataPrototype(body.Profile);
        _bodies[id] = body;
        return mesh;
    }

    /// <summary>What the entity's own prototype says goes first.</summary>
    public void Fit(Entity entity, string id)
    {
        if (!_bodies.TryGetValue(id, out var made)) return;
        if (!entity.Has<RagdollComponent>()) AddComponent(entity, new RagdollComponent { Profile = made.Profile.ID });
        else if (!entity.Get<RagdollComponent>().Profile.IsValid) entity.Get<RagdollComponent>().Profile = made.Profile.ID;
        if (!entity.Has<BodyLayersComponent>()) AddComponent(entity, new BodyLayersComponent { Parts = new(made.Layers) });
        if (entity.Has<BodyComponent>() && entity.Get<BodyComponent>().Organs is null or { Count: 0 })
            entity.Get<BodyComponent>().Organs = made.Organs.Select(OrganAuthoring.Clone).ToList();
    }
}
