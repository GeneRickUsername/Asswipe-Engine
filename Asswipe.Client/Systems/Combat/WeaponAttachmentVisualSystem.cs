using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Armor;
using Asswipe.Client.Graphics.Weapons;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Renders procedural auxiliary geometry for mounted weapon attachments:
/// <list type="bullet">
/// <item>Magnification-scaled 3D etched ballistic reticles inside optical scopes (<see cref="ScopeReticleMeshGenerator"/>).</item>
/// <item>Bandolier-style procedural rifle sling straps (<see cref="GarmentMeshGenerator.BuildStrapRibbon"/>) wrapping
/// around the wearer's chest/shoulder when a rifle with a mounted <see cref="WeaponAttachmentKind.Sling"/> is carried.</item>
/// </list>
/// </summary>
public sealed class WeaponAttachmentVisualSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 44; // after WeaponPlacementSystem and GarmentSystem

    private static readonly QueryDescription Attachments = new QueryDescription().WithAll<WeaponAttachmentComponent, TransformComponent>();

    private readonly Dictionary<Entity, Entity> _reticles = new();
    private readonly Dictionary<string, uint> _reticleMeshCache = new(StringComparer.Ordinal);
    private readonly Dictionary<Entity, Entity> _slingStraps = new();
    private uint _slingStrapMeshId;
    private readonly List<Entity> _list = new();
    private readonly List<Entity> _stale = new();

    private static readonly Vector3[] SlingBandolierAnchors =
    [
        new( 0.155f,  0.225f,  0.045f), // left shoulder crest
        new( 0.045f,  0.040f,  0.195f), // upper front chest
        new(-0.145f, -0.175f,  0.145f), // lower right ribs
        new(-0.195f, -0.215f, -0.020f), // right hip side
        new(-0.045f, -0.040f, -0.175f), // mid back
        new( 0.145f,  0.185f, -0.125f), // left shoulder blade
    ];

    [Event]
    public void OnEntityBeforeDeleted(ref EntityBeforeDeletedEvent ev)
    {
        if (_reticles.Remove(ev.Entity, out var r) && SkeletonHierarchy.IsAlive(r)) DespawnEntity(r);
        if (_slingStraps.Remove(ev.Entity, out var s) && SkeletonHierarchy.IsAlive(s)) DespawnEntity(s);
    }

    public override void Update(float deltaTime)
    {
        _list.Clear();
        Core.World.Query(in Attachments, (Entity e) => _list.Add(e));

        foreach (var e in _list)
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            var att = e.Get<WeaponAttachmentComponent>();

            if (att.Kind == WeaponAttachmentKind.Optic && att.Magnification > 1.01f)
            {
                SyncScopeReticle(e, in att);
            }
            else if (att.Kind == WeaponAttachmentKind.Sling)
            {
                SyncRifleSling(e);
            }
        }

        _stale.Clear();
        foreach (var key in _reticles.Keys) if (!SkeletonHierarchy.IsAlive(key)) _stale.Add(key);
        foreach (var key in _stale)
        {
            if (SkeletonHierarchy.IsAlive(_reticles[key])) DespawnEntity(_reticles[key]);
            _reticles.Remove(key);
        }

        _stale.Clear();
        foreach (var key in _slingStraps.Keys) if (!SkeletonHierarchy.IsAlive(key)) _stale.Add(key);
        foreach (var key in _stale)
        {
            if (SkeletonHierarchy.IsAlive(_slingStraps[key])) DespawnEntity(_slingStraps[key]);
            _slingStraps.Remove(key);
        }
    }

    private void SyncScopeReticle(Entity scopeEntity, in WeaponAttachmentComponent att)
    {
        if (!_reticles.TryGetValue(scopeEntity, out var vis) || !SkeletonHierarchy.IsAlive(vis))
        {
            string key = $"reticle:{att.TubeRadiusM:F4}:{att.Magnification:F2}:{att.FocalLengthM:F3}:{att.OpticalAxisY:F4}:{att.ReticleZOffset:F4}";
            if (!_reticleMeshCache.TryGetValue(key, out uint meshId) || _meshes.GetMesh(meshId) == null)
            {
                var center = new Vector3(0f, att.OpticalAxisY, att.ReticleZOffset);
                var (verts, idx) = ScopeReticleMeshGenerator.BuildReticle(att.TubeRadiusM, att.Magnification, att.FocalLengthM, center);
                meshId = _meshes.UploadDynamicMesh(verts, idx);
                _meshes.GetMesh(meshId)?.AddRef();
                _reticleMeshCache[key] = meshId;
            }
            if (meshId == 0) return;
            vis = Core.World.Create(
                new TransformComponent { Position = default, Rotation = Quaternion.Identity, Scale = Vector3.One },
                new RenderMeshComponent { MeshId = meshId }
            );
            _reticles[scopeEntity] = vis;
        }

        var scopeTx = scopeEntity.Get<TransformComponent>();
        ref var rt = ref vis.Get<TransformComponent>();
        rt.Position = scopeTx.WorldMatrix.GetTranslation();
        rt.Rotation = BoneColliderMath.ExtractRotation(scopeTx.WorldMatrix);
        rt.Scale = Vector3.One;
        rt.WorldMatrix = rt.LocalMatrix;
    }

    private void SyncRifleSling(Entity slingEntity)
    {
        // Only render the bandolier-style body strap when the sling is mounted on a rifle carried by a character.
        Entity wearer = FindWearerOfMountedWeapon(slingEntity);
        if (!SkeletonHierarchy.IsAlive(wearer))
        {
            if (_slingStraps.Remove(slingEntity, out var old) && SkeletonHierarchy.IsAlive(old)) DespawnEntity(old);
            return;
        }

        var bones = SkeletonHierarchy.BoneMap(wearer);
        if (!bones.TryGetValue("chest", out var chest) || !SkeletonHierarchy.IsAlive(chest)) return;

        if (!_slingStraps.TryGetValue(slingEntity, out var vis) || !SkeletonHierarchy.IsAlive(vis))
        {
            if (_slingStrapMeshId == 0 || _meshes.GetMesh(_slingStrapMeshId) == null)
            {
                var (verts, idx) = GarmentMeshGenerator.BuildStrapRibbon(
                    SlingBandolierAnchors,
                    Vector3.Zero,
                    width: 0.042f,
                    thickness: 0.006f,
                    closedLoop: true,
                    color: new Vector4(0.18f, 0.19f, 0.14f, 1f),
                    materialSlot: 0);
                _slingStrapMeshId = _meshes.UploadDynamicMesh(verts, idx);
                _meshes.GetMesh(_slingStrapMeshId)?.AddRef();
            }
            if (_slingStrapMeshId == 0) return;
            vis = Core.World.Create(
                new TransformComponent { Position = default, Rotation = Quaternion.Identity, Scale = Vector3.One },
                new RenderMeshComponent { MeshId = _slingStrapMeshId }
            );
            _slingStraps[slingEntity] = vis;
        }

        var world = SkeletonHierarchy.ComputeWorldMatrix(chest);
        ref var st = ref vis.Get<TransformComponent>();
        st.Position = world.GetTranslation();
        st.Rotation = BoneColliderMath.ExtractRotation(world);
        st.Scale = Vector3.One;
        st.WorldMatrix = st.LocalMatrix;
    }

    private static Entity FindWearerOfMountedWeapon(Entity sling)
    {
        if (!sling.Has<ParentComponent>()) return Entity.Null;
        var gun = sling.Get<ParentComponent>().Parent;
        if (!SkeletonHierarchy.IsAlive(gun)) return Entity.Null;

        // Walk up parent chain to find the character rig carrying this rifle (either in hand or holstered).
        Entity cur = gun;
        for (int depth = 0; depth < 12 && SkeletonHierarchy.IsAlive(cur); depth++)
        {
            if (cur.Has<NaturalWeaponsComponent>()) return cur;
            if (!cur.Has<ParentComponent>()) break;
            cur = cur.Get<ParentComponent>().Parent;
        }
        return Entity.Null;
    }
}
