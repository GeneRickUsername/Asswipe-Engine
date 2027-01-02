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
/// </list>
/// Note: Mounted <see cref="WeaponAttachmentKind.Sling"/> attachments (<c>RifleSling</c>) are simulated and rendered
/// dynamically between each rifle's <c>SlingFront</c> and <c>SlingRear</c> swivels by <see cref="WeaponSlingSystem"/>.
/// </summary>
public sealed class WeaponAttachmentVisualSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _meshes = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 44; // after WeaponPlacementSystem and GarmentSystem

    private static readonly QueryDescription Attachments = new QueryDescription().WithAll<WeaponAttachmentComponent, TransformComponent>();

    private readonly Dictionary<Entity, Entity> _reticles = new();
    private readonly Dictionary<string, uint> _reticleMeshCache = new(StringComparer.Ordinal);
    private readonly List<Entity> _list = new();
    private readonly List<Entity> _stale = new();

    [Event]
    public void OnEntityBeforeDeleted(ref EntityBeforeDeletedEvent ev)
    {
        if (_reticles.Remove(ev.Entity, out var r) && SkeletonHierarchy.IsAlive(r)) DespawnEntity(r);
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
        }

        _stale.Clear();
        foreach (var key in _reticles.Keys) if (!SkeletonHierarchy.IsAlive(key)) _stale.Add(key);
        foreach (var key in _stale)
        {
            if (SkeletonHierarchy.IsAlive(_reticles[key])) DespawnEntity(_reticles[key]);
            _reticles.Remove(key);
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
}
