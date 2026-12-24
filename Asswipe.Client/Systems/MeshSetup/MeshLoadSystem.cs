using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.MeshSetup;

public sealed partial class MeshLoadSystem : EntitySystem
{
    [Dependency] private VulkanMeshManager _mesh = default!;
    [Dependency] private CreatureBodySystem _creatures = default!;
    [Dependency] private EntityHierarchySystem _hierarchy = default!; // Injected for parent/child mapping

    // Arch: Declarative query to scan entities requesting mesh loading/updates
    private readonly QueryDescription _meshLoadQueryDesc = new QueryDescription()
        .WithAll<LoadMeshComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    private readonly List<Entity> _pending = new();

    public override void Update(float deltaTime)
    {
        // Collect first: loading adds/removes components (and spawns bone entities), which must not happen while Arch
        // is iterating the archetype chunks of the query.
        _pending.Clear();
        Core.World.Query(in _meshLoadQueryDesc, (Entity entity) => _pending.Add(entity));

        foreach (var entity in _pending)
        {
            if (!entity.IsAlive() || !entity.Has<LoadMeshComponent>()) continue;
            LoadMesh(entity, entity.Get<LoadMeshComponent>());
        }
    }

    private void LoadMesh(Entity entity, LoadMeshComponent meshComp)
    {
        if (string.IsNullOrEmpty(meshComp.MeshPath))
        {
            LogError($"Mesh path is empty for entity #{entity.Id}");
            RemoveComponent<LoadMeshComponent>(entity);
            return;
        }

        uint loadedId;
        string? creature = CreatureMesh.IdIn(meshComp.MeshPath);
        try
        {
            loadedId = creature != null
                ? _mesh.GetOrMake(meshComp.MeshPath, () => _creatures.Make(creature))
                : _mesh.GetOrLoadMesh(meshComp.MeshPath, meshComp.Offset);
        }
        catch (Exception ex)
        {
            LogError($"Failed to load mesh '{meshComp.MeshPath}' for entity #{entity.Id}: {ex.Message}");
            RemoveComponent<LoadMeshComponent>(entity);
            return;
        }

        bool isMeshChanged = false;

        if (!Core.World.Has<RenderMeshComponent>(entity))
        {
            AddComponent(entity, new RenderMeshComponent { MeshId = loadedId });
            isMeshChanged = true;
        }
        else
        {
            ref var mesh = ref Core.World.Get<RenderMeshComponent>(entity);
            if (mesh.MeshId != loadedId)
            {
                _mesh.UnloadMesh(mesh.MeshId);
                mesh.MeshId = loadedId;
                isMeshChanged = true;
            }
            else
            {
                // Same mesh requested again: GetOrLoadMesh took another reference we don't need.
                _mesh.UnloadMesh(loadedId);
            }
        }

        // If mesh changed, clean up old skeleton and rebuild
        if (isMeshChanged)
        {
            ClearSkeletonHierarchy(entity);
            RebuildSkeletonHierarchy(entity, loadedId);
        }
        if (creature != null) _creatures.Fit(entity, creature);

        LogInfo($"Loaded Mesh ID {loadedId} for entity #{entity.Id}");

        // RemoveOneShot / Persistent watcher toggle:
        RemoveComponent<LoadMeshComponent>(entity);
    }

    /// <summary>
    /// Despawns the whole bone hierarchy (root node and everything below it, bones or not) and removes the skeleton
    /// components. ParentCleanupSystem cascades the despawn and unlinks the root from the mesh entity's children.
    /// </summary>
    private void ClearSkeletonHierarchy(Entity entity)
    {
        if (entity.Has<SkeletonComponent>())
        {
            var skeleton = entity.Get<SkeletonComponent>();

            if (SkeletonHierarchy.IsAlive(skeleton.RootBone))
                DespawnEntity(skeleton.RootBone);

            // Anything that was re-parented out of the tree but still listed as a palette bone.
            if (skeleton.BoneEntities != null)
            {
                foreach (var boneEntity in skeleton.BoneEntities)
                {
                    if (SkeletonHierarchy.IsAlive(boneEntity))
                        DespawnEntity(boneEntity);
                }
            }

            RemoveComponent<SkeletonComponent>(entity);
        }

        if (entity.Has<SkinnedMeshComponent>())
            RemoveComponent<SkinnedMeshComponent>(entity);
    }

    private void RebuildSkeletonHierarchy(Entity entity, uint meshId)
    {
        AssimpSkeletonData? skeletonData = _mesh.GetMesh(meshId)?.SkeletonData;
        if (skeletonData == null || skeletonData.BoneCount == 0) return;

        // Only spawn nodes that are bones or ancestors of bones: they are the ones whose transforms reach the palette.
        var needed = new HashSet<AssimpNodeData>(ReferenceEqualityComparer.Instance);
        MarkBoneAncestry(skeletonData.RootNode, skeletonData.BoneInfo, needed);

        Entity rootBone = BuildBoneEntityTree(skeletonData.RootNode, skeletonData.BoneInfo, needed, entity);
        if (!SkeletonHierarchy.IsAlive(rootBone))
        {
            LogError($"Skeleton for entity #{entity.Id} has {skeletonData.BoneCount} bones but none were found in the node tree.");
            return;
        }

        var inverseBind = new Matrix4x4[skeletonData.BoneCount];
        Array.Fill(inverseBind, Matrix4x4.Identity);
        foreach (var (_, (index, invBind)) in skeletonData.BoneInfo)
        {
            if (index < inverseBind.Length)
                inverseBind[index] = invBind;
        }

        if (!Matrix4x4.Invert(skeletonData.RootNode.Transformation, out Matrix4x4 globalInverse) || !SkeletonHierarchy.IsFinite(globalInverse))
            globalInverse = Matrix4x4.Identity;

        var skeleton = new SkeletonComponent
        {
            RootBone = rootBone,
            InverseBindPoses = inverseBind,
            GlobalInverseTransform = globalInverse
        };

        int assigned = SkeletonHierarchy.RebuildBoneTable(ref skeleton, out int conflicts);
        if (assigned != skeleton.BoneCount || conflicts > 0)
            LogWarning($"Skeleton for entity #{entity.Id}: {assigned}/{skeleton.BoneCount} palette slots bound to bones, {conflicts} conflicts.");

        AddComponent(entity, skeleton);
        AddComponent(entity, new SkinnedMeshComponent
        {
            BoneMatrixOffset = 0,
            FinalBoneMatrices = new Matrix4x4[skeleton.BoneCount],
            PaletteValid = false
        });

        // Let TransformRecursionSystem compute world matrices for the freshly spawned bones.
        if (!rootBone.Has<TransformDirtyComponent>())
            AddComponent(rootBone, new TransformDirtyComponent());
    }

    /// <summary>Marks every node that is a bone or has a bone somewhere below it. Returns whether <paramref name="node"/> was marked.</summary>
    private static bool MarkBoneAncestry(
        AssimpNodeData node,
        Dictionary<string, (uint Index, Matrix4x4 InvBindPose)> boneIndexMap,
        HashSet<AssimpNodeData> needed)
    {
        bool keep = boneIndexMap.ContainsKey(node.Name);
        foreach (var child in node.Children)
            keep |= MarkBoneAncestry(child, boneIndexMap, needed);

        if (keep) needed.Add(node);
        return keep;
    }

    private Entity BuildBoneEntityTree(
        AssimpNodeData node,
        Dictionary<string, (uint Index, Matrix4x4 InvBindPose)> boneIndexMap,
        HashSet<AssimpNodeData> needed,
        Entity parentEntity)
    {
        if (!needed.Contains(node))
            return Entity.Null;

        Entity boneEntity = SpawnEntity();

        // Parent-child link is the source of truth for the skeleton's shape.
        _hierarchy.AttachChild(parentEntity, boneEntity);

        // Decompose the local transform into TRS. Shear or a degenerate matrix can't be represented by
        // TransformComponent; fall back to translation only rather than writing NaNs.
        if (!Matrix4x4.Decompose(node.Transformation, out Vector3 scale, out Quaternion rotation, out Vector3 translation) ||
            !float.IsFinite(rotation.X) || !float.IsFinite(rotation.Y) || !float.IsFinite(rotation.Z) || !float.IsFinite(rotation.W) ||
            !float.IsFinite(scale.X) || !float.IsFinite(scale.Y) || !float.IsFinite(scale.Z))
        {
            LogWarning($"Node '{node.Name}' has a non-TRS transform; using its translation only.");
            translation = node.Transformation.Translation;
            rotation = Quaternion.Identity;
            scale = Vector3.One;
        }

        AddComponent(boneEntity, new TransformComponent
        {
            Position = translation.ToDouble(),
            Rotation = Quaternion.Normalize(rotation),
            Scale = scale,
            WorldMatrix = Matrix4X4<double>.Identity
        });

        if (boneIndexMap.TryGetValue(node.Name, out var boneData))
        {
            AddComponent(boneEntity, new BoneComponent
            {
                BoneIndex = boneData.Index,
                InverseBindMatrix = boneData.InvBindPose,
                BoneName = node.Name
            });
        }

        // Children are attached in import order, so ChildrenComponent preserves the authored sibling order.
        foreach (var childNode in node.Children)
            BuildBoneEntityTree(childNode, boneIndexMap, needed, boneEntity);

        return boneEntity;
    }
}
