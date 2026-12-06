using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;


public sealed class PrototypePreviewSpawnerSystem : EntitySystem
{
    public Entity CameraEntity { get; private set; } = Entity.Null;
    public Entity LightSun { get; private set; } = Entity.Null;
    /*
    public bool IsEntityAlive(Entity entity) => entity != Entity.Null && entity.IsAlive();

    public (Entity Camera, Entity Sun) EnsurePreviewLightingAndCamera()
    {
        if (!IsEntityAlive(CameraEntity))
        {
            CameraEntity = CreatePreviewCamera();
        }

        if (!IsEntityAlive(LightSun))
        {
            LightSun = CreatePreviewSunLight();
        }

        return (CameraEntity, LightSun);
    }

    private Entity CreatePreviewCamera()
    {
        return Proto.SpawnFromPrototype("EditorCamera");
    }

    private Entity CreatePreviewSunLight()
    {
        return Proto.SpawnFromPrototype("LightSun");
    }

    public Entity ClearAndSpawn(string prototypeId, IEnumerable<Entity>? protectedEntities = null)
    {
        var (camera, sun) = EnsurePreviewLightingAndCamera();

        var keepSet = new HashSet<Entity> { camera, sun };
        if (protectedEntities != null)
        {
            foreach (var e in protectedEntities)
            {
                if (IsEntityAlive(e))
                    keepSet.Add(e);
            }
        }

        // Collect first so we do not mutate archetype chunks mid-query
        var toDestroy = new List<Entity>();
        var allQuery = new QueryDescription();
        Core.World.Query(in allQuery, (Entity entity) =>
        {
            if (!keepSet.Contains(entity))
                toDestroy.Add(entity);
        });

        foreach (var entity in toDestroy)
        {
            if (entity.IsAlive())
                DespawnEntity(entity);
        }

        if (string.IsNullOrWhiteSpace(prototypeId))
            return Entity.Null;

        Entity spawned = Proto.SpawnFromPrototype(prototypeId);
        if (!spawned.IsAlive())
            return Entity.Null;

        // Ensure a root transform exists even on minimal prototypes
        if (!spawned.Has<TransformComponent>())
        {
            AddComponent(spawned, new TransformComponent
            {
                Position = new Vector3D<double>(0.0, 0.0, 0.0),
                Rotation = Quaternion.Identity,
                Scale = new Vector3(1, 1, 1)
            });
        }

        return spawned;
    }

    public List<string> CollectBoneNames(Entity root)
    {
        var names = new List<string>();
        if (!root.IsAlive())
            return names;

        if (Core.World.Has<SkeletonComponent>(root))
        {
            var skel = Core.World.Get<SkeletonComponent>(root);
            if (skel.BoneEntities != null)
            {
                foreach (var boneEntity in skel.BoneEntities)
                {
                    if (boneEntity.IsAlive() && Core.World.Has<BoneComponent>(boneEntity))
                    {
                        string boneName = Core.World.Get<BoneComponent>(boneEntity).BoneName;
                        if (!string.IsNullOrWhiteSpace(boneName) && !names.Contains(boneName))
                            names.Add(boneName);
                    }
                }
            }
        }

        if (Core.World.Has<ChildrenComponent>(root))
        {
            var children = Core.World.Get<ChildrenComponent>(root);
            if (children.Entities != null)
            {
                foreach (var child in children.Entities)
                {
                    if (child.IsAlive() && Core.World.Has<BoneComponent>(child))
                    {
                        string boneName = Core.World.Get<BoneComponent>(child).BoneName;
                        if (!string.IsNullOrWhiteSpace(boneName) && !names.Contains(boneName))
                            names.Add(boneName);
                    }
                }
            }
        }

        return names;
    }

    public bool ApplyIKSetup(Entity rootEntity, IEnumerable<IKChainData> chains, IEnumerable<IKConstraintData>? constraints = null)
    {
        if (!rootEntity.IsAlive())
            return false;

        var setup = new IKSetupComponent
        {
            Chains = new List<IKChainData>(chains),
            Constraints = constraints != null ? new List<IKConstraintData>(constraints) : new List<IKConstraintData>()
        };

        if (Core.World.Has<IKSetupComponent>(rootEntity))
            SetComponent(rootEntity, setup);
        else
            AddComponent(rootEntity, setup);

        return true;
    }

    public Dictionary<string, (Vector3 Position, Vector3 Scale)> CaptureBoneTransforms(Entity rootEntity)
    {
        var result = new Dictionary<string, (Vector3 Position, Vector3 Scale)>();
        if (!rootEntity.IsAlive())
            return result;

        if (Core.World.Has<SkeletonComponent>(rootEntity))
        {
            var skel = Core.World.Get<SkeletonComponent>(rootEntity);
            if (skel.BoneEntities != null)
            {
                foreach (var boneEntity in skel.BoneEntities)
                {
                    if (boneEntity.IsAlive() && Core.World.Has<BoneComponent>(boneEntity) && Core.World.Has<TransformComponent>(boneEntity))
                    {
                        string name = Core.World.Get<BoneComponent>(boneEntity).BoneName;
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            var tr = Core.World.Get<TransformComponent>(boneEntity);
                            result[name] = (
                                new Vector3((float)tr.Position.X, (float)tr.Position.Y, (float)tr.Position.Z),
                                new Vector3((float)tr.Scale.X, (float)tr.Scale.Y, (float)tr.Scale.Z));
                        }
                    }
                }
            }
        }

        if (Core.World.Has<ChildrenComponent>(rootEntity))
        {
            var children = Core.World.Get<ChildrenComponent>(rootEntity);
            if (children.Entities != null)
            {
                foreach (var child in children.Entities)
                {
                    if (child.IsAlive() && Core.World.Has<BoneComponent>(child) && Core.World.Has<TransformComponent>(child))
                    {
                        string name = Core.World.Get<BoneComponent>(child).BoneName;
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            var tr = Core.World.Get<TransformComponent>(child);
                            result[name] = (
                                new Vector3((float)tr.Position.X, (float)tr.Position.Y, (float)tr.Position.Z),
                                new Vector3((float)tr.Scale.X, (float)tr.Scale.Y, (float)tr.Scale.Z));
                        }
                    }
                }
            }
        }

        return result;
    }

    public void ApplyPoseToEntity(Entity rootEntity, IEnumerable<(string BoneName, Vector3 Position, Quaternion Rotation, Vector3 Scale)> bones)
    {
        if (!rootEntity.IsAlive() || bones == null)
            return;

        var poseLookup = new Dictionary<string, (Vector3 Position, Quaternion Rotation, Vector3 Scale)>(
            System.StringComparer.Ordinal);

        foreach (var entry in bones)
        {
            if (!string.IsNullOrWhiteSpace(entry.BoneName))
                poseLookup[entry.BoneName] = (entry.Position, entry.Rotation, entry.Scale);
        }

        if (poseLookup.Count == 0)
            return;

        if (Core.World.Has<SkeletonComponent>(rootEntity))
        {
            var skel = Core.World.Get<SkeletonComponent>(rootEntity);
            if (skel.BoneEntities != null)
            {
                foreach (var boneEntity in skel.BoneEntities)
                    ApplyToBoneEntity(boneEntity, poseLookup);
            }
        }

        if (Core.World.Has<ChildrenComponent>(rootEntity))
        {
            var children = Core.World.Get<ChildrenComponent>(rootEntity);
            if (children.Entities != null)
            {
                foreach (var child in children.Entities)
                    ApplyToBoneEntity(child, poseLookup);
            }
        }
    }

    private void ApplyToBoneEntity(Entity entity, Dictionary<string, (Vector3 Position, Quaternion Rotation, Vector3 Scale)> poseLookup)
    {
        if (!entity.IsAlive() || !Core.World.Has<BoneComponent>(entity) || !Core.World.Has<TransformComponent>(entity))
            return;

        string boneName = Core.World.Get<BoneComponent>(entity).BoneName;
        if (string.IsNullOrWhiteSpace(boneName) || !poseLookup.TryGetValue(boneName, out var target))
            return;

        Quaternion normRot = Quaternion.Normalize(target.Rotation);

        SetComponent(entity, new TransformComponent
        {
            Position = new Vector3D<double>(target.Position.X, target.Position.Y, target.Position.Z),
            Rotation = new Quaternion(normRot.X, normRot.Y, normRot.Z, normRot.W),
            Scale = new Vector3(target.Scale.X, target.Scale.Y, target.Scale.Z)
        });
    }
    */
}

