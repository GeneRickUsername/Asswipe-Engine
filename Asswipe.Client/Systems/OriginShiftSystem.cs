using Arch.Core.Extensions;
using Asswipe.Client.Systems;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Systems;

/*
public sealed class OriginShiftSystem : EntitySystem
{
    [Dependency] private CameraSystem _camera = default!;

    private const double ShiftThreshold = 5000.0;

    // Arch: Declare a QueryDescription for transform processing
    private readonly QueryDescription _transformQueryDesc = new QueryDescription()
        .WithAll<TransformComponent>();

    // Route execution to the PrePhysics phase in your SystemRegistry schedule
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        // Pass the world instance to your CameraSystem query helper
        var camera = _camera.GetCamera();
        if (camera.transform is not { } transform)
            return;

        UpdateFloatingOrigin(transform.WorldMatrix.GetTranslation());
    }

    public void UpdateFloatingOrigin(Vector3D<double> cameraPosition)
    {
        if (cameraPosition.LengthSquared > (ShiftThreshold * ShiftThreshold))
        {
            // 1. Calculate the shift offset
            Vector3D<double> shiftOffset = cameraPosition;

            // 2. Shift the camera back to zero (handled locally or via transform reset)
            cameraPosition = Vector3D<double>.Zero;

            // 3. Shift all active world entities using Arch's world.Query
            Core.World.Query(in _transformQueryDesc, (Entity e, ref TransformComponent transform) =>
            {
                if (e.Has<ParentComponent>())
                    return;

                transform.Position -= shiftOffset;
            });

            LogInfo($"Floating origin shifted by {shiftOffset} to prevent float jitter.");
        }
    }
}
*/