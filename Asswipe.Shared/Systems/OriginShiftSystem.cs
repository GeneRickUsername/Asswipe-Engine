using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Pipelines;
using Flecs.NET.Core; // Ensure Flecs core namespace is included for entity relationship helpers
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems;

public sealed class OriginShiftSystem : EntitySystem
{
    private const double ShiftThreshold = 5000.0;
    private Query<CameraComponent, TransformComponent> _cameraQuery;
    private Query<TransformComponent> _transformQuery;

    public override void RegisterSystem() { }
    public void RegisterSystem1(EngineApp engine, Core core, World world)
    {
        _cameraQuery = world.Query<CameraComponent, TransformComponent>();
        _transformQuery = world.Query<TransformComponent>();

        world.System("OriginShiftSystem")
            .Kind<PrePhysicsPipeline>()
            .Run((Iter it) =>
            {
                Vector3D<double> cameraPosition = Vector3D<double>.Zero;
                bool cameraFound = false;

                _cameraQuery.Each((ref CameraComponent cam, ref TransformComponent camTransform) =>
                {
                    if (cam.IsActive && !cameraFound)
                    {
                        cameraPosition = camTransform.WorldMatrix.GetTranslation();
                        cameraFound = true;
                    }
                });

                if (cameraPosition.ToFloat().Length() > ShiftThreshold)
                {
                    _transformQuery.Each((Entity e, ref TransformComponent transform) =>
                    {
                        Entity parent = e.Parent();
                        if (parent != Entity.Null() && parent.Has<TransformComponent>())
                            return;
                        LogInfo($"[OriginShift] Shifting entity {e} from {transform.Position} by {cameraPosition}");
                        transform.Position -= cameraPosition;
                    });

                    LogInfo($"[OriginShift] World shifted by {cameraPosition} to prevent floating-point precision loss.");
                }
            });
    }
}