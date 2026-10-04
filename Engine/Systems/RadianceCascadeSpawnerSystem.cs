using System;
using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Engine.Systems;

public sealed partial class RadianceCascadeSpawnerSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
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
                                    Position = Vector3D<double>.Zero,
                                    Scale = Vector3.One
                                });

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
            .Iter((Iter it, Span<TransformComponent> transforms, Span<CascadeProbeTagComponent> tags, Span<LightProbeComponent> probes) =>
            {
                if (!world.Has<RadianceCascadeManagerComponent>()) return;
                ref readonly var cascadeMgr = ref world.Get<RadianceCascadeManagerComponent>();

                // Cache active camera position once outside probe loop
                Vector3 cameraPos = Vector3.Zero;
                bool cameraFound = false;

                world.Query<TransformComponent, CameraComponent>().Each((ref TransformComponent camTransform, ref CameraComponent cam) =>
                {
                    if (cam.IsActive && !cameraFound)
                    {
                        cameraPos = camTransform.WorldMatrix.GetTranslation().ToFloat();
                        cameraFound = true;
                    }
                });

                if (!cameraFound) return;

                int dim = cascadeMgr.GridDimension;
                float halfExtent = (dim - 1) * 0.5f;

                for (int i = 0; i < it.Count(); i++)
                {
                    ref var probeTransform = ref transforms[i];
                    ref readonly var tag = ref tags[i];

                    int cIdx = tag.CascadeIndex;
                    if (cIdx >= cascadeMgr.CascadeSpacings.Length) continue;

                    float spacing = cascadeMgr.CascadeSpacings[cIdx];

                    Vector3 snappedCenter = new Vector3(
                        MathF.Floor(cameraPos.X / spacing) * spacing,
                        MathF.Floor(cameraPos.Y / spacing) * spacing,
                        MathF.Floor(cameraPos.Z / spacing) * spacing
                    );

                    Vector3 localOffset = new Vector3(
                        (tag.GridIndex.X - halfExtent) * spacing,
                        (tag.GridIndex.Y - halfExtent) * spacing,
                        (tag.GridIndex.Z - halfExtent) * spacing
                    );

                    Vector3 targetWorldPos = snappedCenter + localOffset;
                    probeTransform.Position = targetWorldPos.ToDouble();
                    probeTransform.WorldMatrix = Matrix4X4.CreateTranslation(targetWorldPos.ToDouble());
                }
            });
    }
}