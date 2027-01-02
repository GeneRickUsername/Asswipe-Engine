using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.MeshSetup;

/// <summary>Makes creatures out of their parts, and gives each one in the world what its parts bring: hit shapes, layers, organs, legs to walk on and blows to strike.</summary>
public sealed class CreatureBodySystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;

    private readonly Dictionary<string, (CreatureBody Body, CreatureMotion Motion)> _bodies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (CreatureFur Fur, uint FurMeshId)> _furs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (CreatureHair Hair, uint HairMeshId)> _hairs = new(StringComparer.Ordinal);

    private readonly Dictionary<string, CreaturePrototype> _drafts = new(StringComparer.Ordinal);

    /// <summary>A creature that isn't saved can be made under this name, until it is withdrawn.</summary>
    public void Offer(string id, CreaturePrototype creature) => _drafts[id] = creature;

    public void Withdraw(string id)
    {
        _drafts.Remove(id);
        _bodies.Remove(id);
        if (_furs.Remove(id, out var fur) && fur.FurMeshId != 0)
            _meshes.UnloadMesh(fur.FurMeshId);
        if (_hairs.Remove(id, out var hair) && hair.HairMeshId != 0)
            _meshes.UnloadMesh(hair.HairMeshId);
    }

    public override void RegisterSystem() { }
    public override void Update(float deltaTime) { }

    /// <summary>Joins a creature. Its hit shapes get the name of its mesh path. One that is posed brings only its skin and bones.</summary>
    public MeshData Make(string id)
    {
        var creature = _drafts.GetValueOrDefault(id) ?? Proto.TryIndex<CreaturePrototype>(id) ?? throw new InvalidOperationException($"There is no creature '{id}'.");
        var mesh = CreatureMesh.Build(creature, Proto, path => _meshes.ReadFile(path), out var sources);
        if (creature.Posed)
        {
            CacheFur(id, creature, mesh, sources);
            return mesh;
        }
        var motion = CreatureMotion.Of(mesh, sources, part => Proto.TryIndex<CreaturePartPrototype>(part));
        mesh = CreatureMotion.Lifted(mesh, motion.Lift);
        CacheFur(id, creature, mesh, sources);
        var body = CreatureBody.Of(CreatureMesh.Prefix + id, mesh, sources, part => Proto.TryIndex<CreaturePartPrototype>(part));
        Proto.RegisterDataPrototype(body.Profile);
        _bodies[id] = (body, motion);
        return mesh;
    }

    private void CacheFur(string id, CreaturePrototype creature, MeshData mesh, BoneSource[] sources)
    {
        if (_furs.Remove(id, out var old) && old.FurMeshId != 0)
            _meshes.UnloadMesh(old.FurMeshId);
        var (effFur, furMesh) = CreatureFurMesh.Build(creature, mesh, sources);
        if (effFur != null && furMesh != null)
        {
            string furKey = CreatureMesh.Prefix + id + CreatureFurMesh.KeySuffix;
            _meshes.Forget(furKey);
            uint furMeshId = _meshes.GetOrMake(furKey, () => furMesh);
            _furs[id] = (effFur, furMeshId);
        }
        if (_hairs.Remove(id, out var oldHair) && oldHair.HairMeshId != 0)
            _meshes.UnloadMesh(oldHair.HairMeshId);
        if (creature.Hair is { Active: true } h && ProceduralHairCardMesh.Build(h, mesh) is { } hairMesh)
        {
            string hairKey = CreatureMesh.Prefix + id + ProceduralHairCardMesh.KeySuffix;
            _meshes.Forget(hairKey);
            uint hairMeshId = _meshes.GetOrMake(hairKey, () => hairMesh);
            _hairs[id] = (h, hairMeshId);
        }
    }

    /// <summary>What the entity's own prototype says goes first.</summary>
    public void Fit(Entity entity, string id)
    {
        if (_furs.TryGetValue(id, out var furInfo))
        {
            if (entity.Has<FurComponent>()) entity.Get<FurComponent>() = FurComponent.From(furInfo.Fur, furInfo.FurMeshId);
            else AddComponent(entity, FurComponent.From(furInfo.Fur, furInfo.FurMeshId));
        }
        else if (_bodies.ContainsKey(id) && entity.Has<FurComponent>())
        {
            RemoveComponent<FurComponent>(entity);
        }
        if (_hairs.TryGetValue(id, out var hairInfo))
        {
            var hc = HairCardsComponent.From(hairInfo.Hair, hairInfo.HairMeshId);
            if (entity.Has<HairCardsComponent>()) entity.Get<HairCardsComponent>() = hc;
            else AddComponent(entity, hc);
        }
        if (!_bodies.TryGetValue(id, out var known)) return;
        var (made, motion) = known;
        if (!entity.Has<CreatureRigComponent>()) AddComponent(entity, new CreatureRigComponent());
        entity.Get<CreatureRigComponent>().Spine = motion.Spine;
        if (entity.Has<CombatMovementComponent>()) FitMotion(entity, motion);
        if (!entity.Has<RagdollComponent>()) AddComponent(entity, new RagdollComponent { Profile = made.Profile.ID });
        else if (!entity.Get<RagdollComponent>().Profile.IsValid) entity.Get<RagdollComponent>().Profile = made.Profile.ID;
        if (!entity.Has<BodyLayersComponent>()) AddComponent(entity, new BodyLayersComponent { Parts = new(made.Layers) });
        if (entity.Has<BodyComponent>() && entity.Get<BodyComponent>().Organs is null or { Count: 0 })
            entity.Get<BodyComponent>().Organs = made.Organs.Select(OrganAuthoring.Clone).ToList();
    }

    /// <summary>For one that moves about by itself.</summary>
    private void FitMotion(Entity entity, CreatureMotion motion)
    {
        if (!entity.Has<FabrikChainSourceComponent>())
            AddComponent(entity, new FabrikChainSourceComponent { Chains = motion.Chains.Select(c => c with { ResolvedEntities = new() }).ToList() });
        if (motion.Legs.Count > 0 && !entity.Has<ProceduralLocomotionComponent>()) AddComponent(entity, new ProceduralLocomotionComponent { Limbs = new(motion.Legs) });
        // Squaring up is a stance on two legs. This one turns to its enemy with its brain.
        entity.Get<CombatMovementComponent>().FaceTargetRange = 0f;
        if (motion.Blows.Count == 0) return;
        if (!entity.Has<CreatureBlowsComponent>()) AddComponent(entity, new CreatureBlowsComponent { Blows = motion.Blows });
        if (!entity.Has<AiComponent>()) return;
        // It comes as near as its shortest blow needs, and doesn't hold a weapon's distance.
        ref var ai = ref entity.Get<AiComponent>();
        (ai.AttackRange, ai.SpacingTolerance) = (motion.AttackRange, -1f);
    }
}
