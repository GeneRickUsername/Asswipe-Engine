using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Avalonia.Input;

namespace Asswipe.Client.Systems.Editor;

public struct EditorCameraComponent : IComponent
{
    public float Yaw;       // Radians around Y/up
    public float Pitch;     // Radians vertical angle
    public float Distance;  // Distance from (0, 0, 0)
    public float MinDistance;
    public float MaxDistance;
}

public sealed partial class WeaponEditorViewportSystem : EntitySystem
{
    private const float OrbitSensitivity = 0.008f;
    private const float ZoomStep = 0.15f;
    private const float MinPitch = -1.45f; // ~ -83 deg
    private const float MaxPitch = 1.45f;  // ~ +83 deg

    private bool _isOrbiting;
    private bool _isDraggingObject;
    private Entity _draggedEntity = Entity.Null;
    private Vector3 _dragPlaneNormal;
    private Vector3 _dragPlanePoint;
    private Vector3 _dragOffsetFromHit;

    private readonly QueryDescription _cameraQueryDesc = new QueryDescription()
        .WithAll<EditorCameraComponent, TransformComponent>();

    private readonly QueryDescription _selectableQueryDesc = new QueryDescription()
        .WithAll<EditorSelectableComponent, TransformComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void Update(float deltaTime)
    {
        // Grab active editor camera and its current view/projection data
        Entity cameraEntity = Entity.Null;
        EditorCameraComponent cam = default;
        TransformComponent camTransform = default;
        bool hasCamera = false;

        Core.World.Query(in _cameraQueryDesc, (Entity entity, ref EditorCameraComponent c, ref TransformComponent t) =>
        {
            if (hasCamera) return;
            cameraEntity = entity;
            cam = c;
            camTransform = t;
            hasCamera = true;
        });

        if (!hasCamera) return;

        bool cameraModified = false;
        Vector2 mouseDelta = Input.MouseDelta;

        // --- 1. RIGHT CLICK + DRAG: ORBIT AROUND (0, 0, 0) ---
        bool rightDown = Input.IsMouseButtonDown(MouseButton.Right); // Adjust if your Input wrapper uses a custom enum
        if (rightDown)
        {
            _isOrbiting = true;
            if (mouseDelta.X != 0 || mouseDelta.Y != 0)
            {
                cam.Yaw -= mouseDelta.X * OrbitSensitivity;
                cam.Pitch = Math.Clamp(cam.Pitch - mouseDelta.Y * OrbitSensitivity, MinPitch, MaxPitch);
                cameraModified = true;
            }
        }
        else
        {
            _isOrbiting = false;
        }

        // --- 2. MIDDLE MOUSE SCROLL: ZOOM IN / OUT ---
        float scrollDelta = Input.ScrollDelta.Y; // Replace with your scroll accessor if named differently
        if (MathF.Abs(scrollDelta) > 0.0001f)
        {
            float minDist = cam.MinDistance > 0.01f ? cam.MinDistance : 0.15f;
            float maxDist = cam.MaxDistance > minDist ? cam.MaxDistance : 25.0f;

            float factor = MathF.Max(0.1f, 1.0f - scrollDelta * ZoomStep);
            cam.Distance = Math.Clamp(cam.Distance * factor, minDist, maxDist);
            cameraModified = true;
        }

        // Recompute orbit position & look-at (0, 0, 0) whenever camera state changes
        if (cameraModified)
        {
            float dist = cam.Distance > 0.01f ? cam.Distance : 2.0f;
            cam.Distance = dist;

            float cosPitch = MathF.Cos(cam.Pitch);
            Vector3 offset = new Vector3(
                dist * cosPitch * MathF.Sin(cam.Yaw),
                dist * MathF.Sin(cam.Pitch),
                dist * cosPitch * MathF.Cos(cam.Yaw)
            );

            Vector3 eyePos = offset; // Orbiting around origin (0, 0, 0)
            Vector3 forward = Vector3.Normalize(Vector3.Zero - eyePos);
            Vector3 right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
            Vector3 up = Vector3.Cross(right, forward);

            Matrix4x4 lookMatrix = new Matrix4x4(
                right.X, right.Y, right.Z, 0,
                up.X, up.Y, up.Z, 0,
               -forward.X, -forward.Y, -forward.Z, 0,
                0, 0, 0, 1
            );

            camTransform.Position = eyePos.ToDouble();
            camTransform.Rotation = Quaternion.CreateFromRotationMatrix(lookMatrix);

            SetComponent(cameraEntity, cam);
            SetComponent(cameraEntity, camTransform);
            if (!cameraEntity.Has<TransformDirtyComponent>())
                AddComponent(cameraEntity, new TransformDirtyComponent());
        }

        // --- 3. LEFT CLICK + DRAG: SELECT & DRAG OBJECTS ---
        bool leftDown = Input.IsMouseButtonDown(MouseButton.Left);
        bool leftPressed = Input.IsMouseButtonPressed(MouseButton.Left);

        (Vector3 rayOrigin, Vector3 rayDir) = ComputeMouseRay(camTransform);

        if (leftPressed && !_isOrbiting)
        {
            Entity hitEntity = PickSelectableEntity(rayOrigin, rayDir);

            // Clear previous selection
            Core.World.Query(in _selectableQueryDesc, (Entity e, ref EditorSelectableComponent sel) =>
            {
                sel.IsSelected = (e == hitEntity);
            });

            if (hitEntity != Entity.Null && hitEntity.Has<TransformComponent>())
            {
                ref var hitTransform = ref hitEntity.Get<TransformComponent>();
                Vector3 objPos = hitTransform.WorldMatrix.GetTranslation().ToFloat();

                // Plane facing the camera through the grabbed object's position
                Vector3 camForward = Vector3.Normalize(Vector3.Zero - camTransform.Position.ToFloat());
                _dragPlaneNormal = -camForward;
                _dragPlanePoint = objPos;

                if (IntersectRayPlane(rayOrigin, rayDir, _dragPlanePoint, _dragPlaneNormal, out Vector3 hitPoint))
                {
                    _draggedEntity = hitEntity;
                    _dragOffsetFromHit = objPos - hitPoint;
                    _isDraggingObject = true;
                }
            }
            else
            {
                _draggedEntity = Entity.Null;
                _isDraggingObject = false;
            }
        }
        else if (leftDown && _isDraggingObject && _draggedEntity != Entity.Null && _draggedEntity.IsAlive())
        {
            if (IntersectRayPlane(rayOrigin, rayDir, _dragPlanePoint, _dragPlaneNormal, out Vector3 planeHit))
            {
                Vector3 newWorldPos = planeHit + _dragOffsetFromHit;
                ref var targetTransform = ref _draggedEntity.Get<TransformComponent>();
                targetTransform.Position = newWorldPos.ToDouble();

                if (!_draggedEntity.Has<TransformDirtyComponent>())
                    AddComponent(_draggedEntity, new TransformDirtyComponent());
            }
        }
        else if (!leftDown)
        {
            _isDraggingObject = false;
            _draggedEntity = Entity.Null;
        }
    }

    private (Vector3 origin, Vector3 dir) ComputeMouseRay(in TransformComponent camTransform)
    {
        Vector3 origin = camTransform.Position.ToFloat();

        // Convert normalized mouse/viewport coordinates [-1..1] using your camera's FOV and aspect ratio
        Vector2 ndc = Input.NormalizedMouseNDC; // e.g., X in [-1, 1], Y in [-1, 1] (top-down adjusted)
        float fovRad = MathF.PI / 4f; // Match your perspective camera vertical FOV
        float aspect = 16f / 9f;       // Replace with viewport width / height
        float tanHalfFov = MathF.Tan(fovRad * 0.5f);

        Vector3 forward = Vector3.Normalize(Vector3.Zero - origin);
        Vector3 right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        Vector3 up = Vector3.Cross(right, forward);

        Vector3 dir = Vector3.Normalize(
            forward +
            right * (ndc.X * tanHalfFov * aspect) +
            up * (ndc.Y * tanHalfFov)
        );

        return (origin, dir);
    }

    private Entity PickSelectableEntity(Vector3 rayOrigin, Vector3 rayDir)
    {
        Entity bestEntity = Entity.Null;
        float closestDist = float.MaxValue;

        Core.World.Query(in _selectableQueryDesc, (Entity entity, ref EditorSelectableComponent sel, ref TransformComponent transform) =>
        {
            Vector3 center = transform.WorldMatrix.GetTranslation().ToFloat();
            float radius = sel.PickRadius > 0.001f ? sel.PickRadius : 0.05f;

            if (IntersectRaySphere(rayOrigin, rayDir, center, radius, out float hitDist) && hitDist < closestDist)
            {
                closestDist = hitDist;
                bestEntity = entity;
            }
        });

        return bestEntity;
    }

    private static bool IntersectRaySphere(Vector3 origin, Vector3 dir, Vector3 center, float radius, out float t)
    {
        Vector3 oc = origin - center;
        float b = Vector3.Dot(oc, dir);
        float c = Vector3.Dot(oc, oc) - radius * radius;
        float discriminant = b * b - c;

        if (discriminant < 0f)
        {
            t = 0f;
            return false;
        }

        float sqrtD = MathF.Sqrt(discriminant);
        t = -b - sqrtD;
        if (t < 0f) t = -b + sqrtD;
        return t >= 0f;
    }

    private static bool IntersectRayPlane(Vector3 origin, Vector3 dir, Vector3 planePoint, Vector3 planeNormal, out Vector3 hitPoint)
    {
        float denom = Vector3.Dot(planeNormal, dir);
        if (MathF.Abs(denom) < 1e-5f)
        {
            hitPoint = planePoint;
            return false;
        }

        float t = Vector3.Dot(planePoint - origin, planeNormal) / denom;
        if (t < 0f)
        {
            hitPoint = planePoint;
            return false;
        }

        hitPoint = origin + dir * t;
        return true;
    }
}