using System.Numerics;
using Asswipe.Client.Components.Graphics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Systems;

public sealed partial class RadianceCascadeSpawnerSystem : EntitySystem
{
    // Arch: Declarative query descriptions
    private readonly QueryDescription _managerQueryDesc = new QueryDescription()
        .WithAll<RadianceCascadeManagerComponent>();

    private readonly QueryDescription _probeQueryDesc = new QueryDescription()
        .WithAll<TransformComponent, CascadeProbeTagComponent, LightProbeComponent>();

    private readonly QueryDescription _cameraQueryDesc = new QueryDescription()
        .WithAll<TransformComponent, CameraComponent>();

    // Route execution to the Main or PrePhysics phase in your SystemRegistry schedule
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        // =========================================================================
        // 1. INITIALIZATION PASS: SPAWN CASCADE PROBE ENTITIES
        // =========================================================================
        Core.World.Query(in _managerQueryDesc, (Entity managerEntity, ref RadianceCascadeManagerComponent cascadeMgr) =>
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
                            // Arch: Create entity and attach components explicitly
                            Entity probeEntity = SpawnEntity();
                            AddComponent(probeEntity,
                                new TransformComponent
                                {
                                    Position = Vector3D<double>.Zero,
                                    Scale = Vector3.One
                                });
                            AddComponent(probeEntity, new LightProbeComponent());
                            AddComponent(probeEntity,
                                new CascadeProbeTagComponent
                                {
                                    CascadeIndex = c,
                                    GridIndex = new Vector3(x, y, z)
                                });
                        }
                    }
                }
            }

            cascadeMgr.IsInitialized = true;
            SetComponent(managerEntity, cascadeMgr);
        });

        // =========================================================================
        // 2. RUNTIME PASS: SNAP & TRACK CASCADE PROBES TO CAMERA POSITION
        // =========================================================================
        RadianceCascadeManagerComponent activeCascadeMgr = default;
        bool managerFound = false;

        Core.World.Query(in _managerQueryDesc, (ref RadianceCascadeManagerComponent mgr) =>
        {
            if (!managerFound && mgr.IsInitialized)
            {
                activeCascadeMgr = mgr;
                managerFound = true;
            }
        });

        if (!managerFound) return;

        // Cache active camera position once outside probe loop
        Vector3 cameraPos = Vector3.Zero;
        bool cameraFound = false;

        Core.World.Query(in _cameraQueryDesc, (ref TransformComponent camTransform, ref CameraComponent cam) =>
        {
            if (cam.IsActive && !cameraFound)
            {
                cameraPos = camTransform.WorldMatrix.GetTranslation().ToFloat();
                cameraFound = true;
            }
        });

        if (!cameraFound) return;

        int gridDim = activeCascadeMgr.GridDimension;
        float halfExtent = (gridDim - 1) * 0.5f;

        // Update all cascade probes using Arch query iteration
        Core.World.Query(in _probeQueryDesc, (ref TransformComponent probeTransform, ref CascadeProbeTagComponent tag) =>
        {
            int cIdx = tag.CascadeIndex;
            if (cIdx >= activeCascadeMgr.CascadeSpacings.Length) return;

            float spacing = activeCascadeMgr.CascadeSpacings[cIdx];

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
        });
    }
}