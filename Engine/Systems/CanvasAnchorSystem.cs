using System;
using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Components.Graphics;
using Asswipe.Engine.Extensions;

namespace Asswipe.Engine.Systems;

public class CanvasAnchorSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        world.System<CanvasAnchorComponent, TransformComponent>()
            .Each((ref CanvasAnchorComponent anchor, ref TransformComponent transform) =>
            {
                // 1. Locate active Camera entity
                Entity? cameraEntity = GetActiveCameraEntity(world);
                if (cameraEntity == null) return;

                if (!world.Has<RenderFrameContextComponent>()) return;
                ref var frameCtx = ref world.GetMut<RenderFrameContextComponent>();

                float width = frameCtx.ViewportWidth;
                float height = frameCtx.ViewportHeight;
                if (width <= 0 || height <= 0) return;

                float aspectRatio = width / height;

                ref var cameraComp = ref cameraEntity.Value.GetMut<CameraComponent>();
                ref var cameraTransform = ref cameraEntity.Value.GetMut<TransformComponent>();

                // 2. Resolve Screen Position from Anchor preset
                Vector2 normalizedScreenPos = GetNormalizedPosition(anchor.Anchor, anchor.ScreenPosition);

                // Convert (0..1) range to Normalized Device Coordinates (NDC) [-1..1]
                // (0,0) Top-Left -> (-1, 1) | (1,1) Bottom-Right -> (1, -1)
                float ndcX = (normalizedScreenPos.X * 2.0f) - 1.0f;
                float ndcY = 1.0f - (normalizedScreenPos.Y * 2.0f);

                // 3. Compute View-Space Dimensions at 'DistanceFromCamera'
                float distance = MathF.Max(anchor.DistanceFromCamera, cameraComp.NearClip + 0.01f);

                // Calculate frustum dimensions at depth Z = distance
                float fovYRad = cameraComp.FieldOfView * (MathF.PI / 180.0f);
                float frustumHeight = 2.0f * distance * MathF.Tan(fovYRad * 0.5f);
                float frustumWidth = frustumHeight * aspectRatio;

                // 4. Calculate local View-Space offsets
                float viewX = (ndcX * 0.5f * frustumWidth) + anchor.PixelOffset.X;
                float viewY = (ndcY * 0.5f * frustumHeight) - anchor.PixelOffset.Y; // Invert Y offset for screen coordinates
                float viewZ = -distance; // Looking down -Z in view space

                Vector3 viewSpacePos = new Vector3(viewX, viewY, viewZ);

                // 5. Transform View-Space position into World-Space
                Vector3 camPos = cameraTransform.Position.ToFloat();
                Quaternion camRot = cameraTransform.Rotation;

                Vector3 worldPos = camPos + Vector3.Transform(viewSpacePos, camRot);

                // 6. Update target entity transform
                transform.Position = worldPos.ToDouble();
                transform.Scale = anchor.Scale;

                if (anchor.FaceCamera)
                    transform.Rotation = camRot;
            });
    }

    private static Vector2 GetNormalizedPosition(AnchorPoint anchor, Vector2 customPos)
    {
        return anchor switch
        {
            AnchorPoint.TopLeft => new Vector2(0.0f, 0.0f),
            AnchorPoint.TopCenter => new Vector2(0.5f, 0.0f),
            AnchorPoint.TopRight => new Vector2(1.0f, 0.0f),
            AnchorPoint.CenterLeft => new Vector2(0.0f, 0.5f),
            AnchorPoint.Center => new Vector2(0.5f, 0.5f),
            AnchorPoint.CenterRight => new Vector2(1.0f, 0.5f),
            AnchorPoint.BottomLeft => new Vector2(0.0f, 1.0f),
            AnchorPoint.BottomCenter => new Vector2(0.5f, 1.0f),
            AnchorPoint.BottomRight => new Vector2(1.0f, 1.0f),
            AnchorPoint.Custom => customPos,
            _ => new Vector2(0.5f, 0.5f)
        };
    }

    private static Entity? GetActiveCameraEntity(World world)
    {
        Entity? activeCam = null;

        world.Query<CameraComponent, TransformComponent>()
            .Each((Entity entity, ref CameraComponent cam, ref TransformComponent _) =>
            {
                if (cam.IsActive)
                {
                    activeCam = entity;
                }
            });

        return activeCam;
    }
}