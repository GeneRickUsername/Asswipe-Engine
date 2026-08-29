using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Graphics;

namespace Asswipe.Engine.Systems;

public sealed partial class RadianceCascadeSpawnerSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        // =========================================================================
        // 1. INITIALIZATION: SPAWN CASCADE PROBE ENTITIES
        // =========================================================================
        world.System<RadianceCascadeManagerComponent>()
            .Kind(Ecs.OnUpdate)
            .Each((Entity entity, ref RadianceCascadeManagerComponent cascadeMgr) =>
            {
                if (cascadeMgr.IsInitialized) return;

                int dim = cascadeMgr.GridDimension;
                int cascades = cascadeMgr.CascadeCount;

                // Instantiate entities for each cascade level grid cell
                for (int c = 0; c < cascades; c++)
                {
                    for (int z = 0; z < dim; z++)
                    {
                        for (int y = 0; y < dim; y++)
                        {
                            for (int x = 0; x < dim; x++)
                            {
                                var probeEntity = world.Entity($"LightProbe_C{c}_{x}_{y}_{z}");

                                probeEntity.Set(new TransformComponent
                                {
                                    Position = Vector3.Zero,
                                    Scale = Vector3.One
                                });

                                probeEntity.Set(new RadianceProbeGatherComponent());

                                probeEntity.Set(new LightProbeComponent());

                                probeEntity.Set(new CascadeProbeTagComponent
                                {
                                    CascadeIndex = c,
                                    GridIndex = new Vector3(x, y, z)
                                });
                            }
                        }
                    }
                }

                cascadeMgr.IsInitialized = true;
            });

        // =========================================================================
        // 2. RUNTIME: SNAP & TRACK CASCADE PROBES TO CAMERA POSITION
        // =========================================================================
        world.System<TransformComponent, CascadeProbeTagComponent, LightProbeComponent>()
            .Kind(Ecs.OnUpdate)
            .Each((Entity probeEntity, ref TransformComponent probeTransform, ref CascadeProbeTagComponent tag, ref LightProbeComponent probeComp) =>
            {
                if (!world.Has<RadianceCascadeManagerComponent>()) return;
                ref var cascadeMgr = ref world.GetMut<RadianceCascadeManagerComponent>();

                // Find active camera position
                Vector3 cameraPos = Vector3.Zero;
                bool cameraFound = false;

                world.Query<TransformComponent, CameraComponent>().Each((ref TransformComponent camTransform, ref CameraComponent cam) =>
                {
                    if (cam.IsActive && !cameraFound)
                    {
                        cameraPos = camTransform.WorldMatrix.Translation;
                        cameraFound = true;
                    }
                });

                if (!cameraFound) return;

                int cIdx = tag.CascadeIndex;
                float spacing = cascadeMgr.CascadeSpacings[cIdx];
                int dim = cascadeMgr.GridDimension;

                // Snap cascade grid origin in discrete steps matching probe spacing
                Vector3 snappedCenter = new Vector3(
                    MathF.Floor(cameraPos.X / spacing) * spacing,
                    MathF.Floor(cameraPos.Y / spacing) * spacing,
                    MathF.Floor(cameraPos.Z / spacing) * spacing
                );

                // Offset cell index so grid center sits at camera snapped origin
                float halfExtent = (dim - 1) * 0.5f;
                Vector3 localOffset = new Vector3(
                    (tag.GridIndex.X - halfExtent) * spacing,
                    (tag.GridIndex.Y - halfExtent) * spacing,
                    (tag.GridIndex.Z - halfExtent) * spacing
                );

                // Update world position of probe entity
                Vector3 targetWorldPos = snappedCenter + localOffset;
                probeTransform.Position = targetWorldPos;
                probeTransform.WorldMatrix = Matrix4x4.CreateTranslation(targetWorldPos);
            });
    }
}