using Asswipe.Client.Engine;
using Asswipe.Client.Systems;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Pipelines;
using Silk.NET.Maths;

namespace Asswipe.Systems;

public sealed class OriginShiftSystem : EntitySystem
{
    [Dependency] private CameraSystem _camera = default!;

    private const double ShiftThreshold = 5000.0;
    private Query<TransformComponent> _transformQuery;

    public override void RegisterSystem() { }
    public void RegisterSystem1(EngineApp engine, Core core, World world)
    {
        _transformQuery = world.Query<TransformComponent>();

        world.System("OriginShiftSystem")
            .Kind<PrePhysicsPipeline>()
            .Run((Iter it) =>
            {
                var camera = _camera.GetCamera();
                if (camera.transform is not { } transform)
                    return;
                UpdateFloatingOrigin(transform.WorldMatrix.GetTranslation());
            });
    }

    public void UpdateFloatingOrigin(Vector3D<double> cameraPosition)
    {
        if (cameraPosition.LengthSquared > (ShiftThreshold * ShiftThreshold))
        {
            // 1. Calculate the shift offset
            Vector3D<double> shiftOffset = cameraPosition;

            // 2. Shift the camera back to zero
            cameraPosition = Vector3D<double>.Zero;

            // 3. Shift all active world entities so their relative positions stay identical
            _transformQuery.Each((Entity e, ref TransformComponent transform) =>
            {
                Entity parent = e.Parent();
                if (parent != Entity.Null() && parent.Has<TransformComponent>())
                    return;
                transform.Position -= shiftOffset;
            });

            LogInfo($"Floating origin shifted by {shiftOffset} to prevent float jitter.");
        }
    }
}
