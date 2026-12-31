using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Moves the bones of skeletal weapon models to where the weapon's working parts are (<see cref="WeaponPose"/>): a gun's from its
/// <see cref="MechanismState"/>, a bow's from how far it is drawn. Also tells where a socket is, as sockets go with their bones.
/// PostPhysics / 45: after WeaponPlacementSystem (40) has placed the models, before SkinningPaletteSystem (100).
/// </summary>
public sealed class WeaponRigSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 45;

    /// <summary>A weapon's model: its bones, and its triangles at rest (for the fingers).</summary>
    public sealed record Model(WeaponSkeleton Skeleton, Vertex[] Vertices, uint[] Indices, IReadOnlyDictionary<string, uint> Bones);

    private static readonly QueryDescription Drawn = new QueryDescription().WithAll<WeaponModelComponent, SkeletonComponent>();
    private readonly Dictionary<string, Model?> _models = new(StringComparer.Ordinal);
    private readonly Dictionary<Entity, BowString> _strings = new();
    private readonly Dictionary<string, BonePose> _pose = new(StringComparer.Ordinal);
    private readonly List<Entity> _scratch = new();

    /// <summary>The weapon the Weapon Editor works on, and the model it is seen in.</summary>
    public (Entity Item, WeaponActionSimulator Weapon)? Preview;

    private WeaponActionSimulator? PreviewOf(Entity item) => Preview is { } preview && preview.Item == item ? preview.Weapon : null;

    /// <summary>What a drawn weapon is: the saved definition, or the one being edited.</summary>
    public WeaponDefinitionPrototype? DefinitionOf(in WeaponModelComponent drawn) =>
        PreviewOf(drawn.Item)?.Definition ?? Proto.TryIndex<WeaponDefinitionPrototype>(drawn.Weapon);

    public Model? ModelOf(WeaponDefinitionPrototype def)
    {
        if (def.Skeleton.Length == 0) return null;
        if (_models.TryGetValue(def.Skeleton, out var model)) return model;
        try
        {
            var mesh = _meshes.GetMesh(_meshes.GetOrLoadMesh(def.Skeleton));
            if (mesh is { SkeletonData: { } bones, SkinSourceVertices: { } vertices, SkinSourceIndices: { } indices }) model = new Model(new WeaponSkeleton(bones), vertices, indices, bones.BoneInfo.ToDictionary(b => b.Key, b => b.Value.Index));
            else LogWarning($"'{def.Skeleton}' of weapon '{def.ID}' has no bones.");
        }
        catch (Exception ex) { LogError($"No model for weapon '{def.ID}': {ex.Message}"); }
        return _models[def.Skeleton] = model;
    }

    /// <summary>How the bones of a carried weapon are now. Good until the next call.</summary>
    public IReadOnlyDictionary<string, BonePose> PoseOf(Entity owner, Entity item, WeaponDefinitionPrototype def, Model model)
    {
        _pose.Clear();
        if (def.Mechanism is { } mechanism)
        {
            if (PreviewOf(item) is { } preview) WeaponPose.Gun(mechanism, preview.Firearm, _pose);
            else if (SkeletonHierarchy.IsAlive(owner) && owner.Has<HeldFirearmComponent>() && owner.Get<HeldFirearmComponent>().Item == item && owner.Has<FirearmComponent>())
                WeaponPose.Gun(mechanism, owner.Get<FirearmComponent>(), _pose);
            else if (SkeletonHierarchy.IsAlive(item) && item.Has<StoredFirearmComponent>()) WeaponPose.Gun(mechanism, item.Get<StoredFirearmComponent>().State, _pose);
        }
        else if (def.Bow is { } bow) WeaponPose.Bow(bow, Pull(owner, item, def), Nocked(owner, item), model.Skeleton.At, _pose);
        return _pose;
    }

    /// <summary>How far the string is back (m).</summary>
    public float Pull(Entity owner, Entity item, WeaponDefinitionPrototype def)
    {
        if (PreviewOf(item) is { } preview) return preview.String.Pull;
        if (InHand(owner, item) && owner.Has<CombatActionComponent>() && owner.Get<CombatActionComponent>() is { State: CombatActionState.Drawing } a)
            return a.DrawAmount * def.Function.DrawLength;
        return _strings.TryGetValue(item, out var loose) ? loose.Pull : 0f;
    }

    private bool Nocked(Entity owner, Entity item) =>
        PreviewOf(item) is { } preview ? preview.ArrowNocked : InHand(owner, item) && item.Get<WeaponItemComponent>().Ammo > 0;

    private static bool InHand(Entity owner, Entity item) =>
        SkeletonHierarchy.IsAlive(owner) && SkeletonHierarchy.IsAlive(item) && item.Has<WeaponItemComponent>() && new WeaponView(owner).Held == item;

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Drawn, (Entity e) => _scratch.Add(e));
        bool crowd = _scratch.Count > 16;
        var eye = crowd ? Asswipe.Client.Context.RenderFrameContext.Eye : default;
        foreach (var e in _scratch)
        {
            var drawn = e.Get<WeaponModelComponent>();
            if (crowd && eye != default && Preview?.Item != drawn.Item &&
                !(SkeletonHierarchy.IsAlive(drawn.Owner) && drawn.Owner.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>() && drawn.Owner.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>().PlayerControlled) &&
                e.Has<TransformComponent>() && (e.Get<TransformComponent>().WorldMatrix.GetTranslation() - eye).LengthSquared > 10.0 * 10.0)
                continue;
            if (DefinitionOf(drawn) is not { } def || ModelOf(def) is not { } model) continue;
            if (def.Bow is { } bow) Snap(drawn, def, bow, Math.Clamp(deltaTime, 0f, 0.05f));
            var pose = PoseOf(drawn.Owner, drawn.Item, def, model);
            foreach (var (name, bone) in SkeletonHierarchy.BoneMap(e))
            {
                if (!SkeletonHierarchy.IsAlive(bone) || !model.Skeleton.TryLocal(name, pose, out var position, out var rotation, out var scale)) continue;
                ref var t = ref bone.Get<TransformComponent>();
                t.Position = position.ToDouble();
                t.Rotation = rotation;
                t.Scale = scale;
            }
        }
        if (_strings.Count > 64)
            foreach (var gone in _strings.Keys.Where(k => !SkeletonHierarchy.IsAlive(k)).ToList()) _strings.Remove(gone);
    }

    /// <summary>A string that is let go snaps back by itself.</summary>
    private void Snap(in WeaponModelComponent drawn, WeaponDefinitionPrototype def, WeaponBow bow, float dt)
    {
        if (drawn.Item == Entity.Null || PreviewOf(drawn.Item) != null) return;
        if (!_strings.TryGetValue(drawn.Item, out var s)) _strings[drawn.Item] = s = new BowString();
        float held = Pull(drawn.Owner, drawn.Item, def);
        if (held != s.Pull) s.Hold(held);
        else s.Relax(bow, dt);
    }
}
