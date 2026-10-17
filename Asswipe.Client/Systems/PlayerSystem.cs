using System.Numerics;
using Asswipe.Client.Components.Planet;
using Asswipe.Client.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Avalonia.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems;

public sealed partial class PlayerMovementSystem : EntitySystem
{
    private float _yaw = -90.0f;
    private float _pitch = 0.0f;
    private const float Sensitivity = 0.1f;
    private bool _isCursorLocked = true;
    private Query<PlanetComponent, TransformComponent> _planetQuery;

    public override void RegisterSystem()
    {
        Input.SetCursorMode(EngineCursorMode.Raw);

        _planetQuery = World.Query<PlanetComponent, TransformComponent>();

        World.System<TransformComponent>("PlayerMovementSystem")
            .With<PlayerComponent>()
            .Each((Entity entity, ref TransformComponent transform) =>
            {
                // --- TOGGLE CURSOR LOCK ---
                if (Input.IsKeyPressed(Key.Escape))
                {
                    _isCursorLocked = !_isCursorLocked;
                    Input.SetCursorMode(_isCursorLocked ? EngineCursorMode.Raw : EngineCursorMode.Normal);
                }

                if (!_isCursorLocked && Input.IsMouseButtonPressed(MouseButton.Left))
                {
                    _isCursorLocked = true;
                    Input.SetCursorMode(EngineCursorMode.Raw);
                }

                if (!_isCursorLocked) return;

                float deltaTime = World.DeltaTime();
                float moveSpeed = 500.0f * deltaTime;
                bool modified = false;

                Vector3D<double> playerPos = transform.WorldMatrix.GetTranslation();

                // --- 1. FIND NEAREST PLANET & COMPUTE UP VECTOR ---
                Vector3D<double> nearestPlanetPos = Vector3D<double>.Zero;
                double closestDistanceSq = double.MaxValue;
                bool planetFound = false;

                _planetQuery.Each((ref PlanetComponent planet, ref TransformComponent planetTransform) =>
                {
                    Vector3D<double> planetPos = planetTransform.WorldMatrix.GetTranslation();
                    double distSq = Vector3D.DistanceSquared(playerPos, planetPos);

                    if (distSq < closestDistanceSq)
                    {
                        closestDistanceSq = distSq;
                        nearestPlanetPos = planetPos;
                        planetFound = true;
                    }
                });

                Vector3 localUp;
                if (planetFound)
                {
                    Vector3D<double> dirFromPlanet = playerPos - nearestPlanetPos;
                    if (dirFromPlanet.LengthSquared > 1e-6)
                    {
                        localUp = Vector3.Normalize(dirFromPlanet.ToFloat());
                    }
                    else
                    {
                        localUp = Vector3.UnitZ; // Fallback +Z if centered at planet core
                    }
                }
                else
                {
                    // Fallback to +Z axis if no planet is found in the world
                    localUp = Vector3.UnitZ;
                }

                // --- 2. MOUSE LOOK (INVERT X FOR NATURAL YAW) ---
                Vector2 mouseDelta = Input.MouseDelta;

                if (mouseDelta.X != 0 || mouseDelta.Y != 0)
                {
                    // Invert mouseDelta.X to align yaw direction with standard FPS controls
                    float xOffset = -mouseDelta.X * Sensitivity;
                    float yOffset = -mouseDelta.Y * Sensitivity;

                    _yaw += xOffset;
                    _pitch = Math.Clamp(_pitch + yOffset, -89.0f, 89.0f);

                    modified = true;
                }

                // --- 3. CONSTRUCT LOCAL TANGENT BASIS ON PLANET SURFACE ---
                // Select reference vector non-parallel to localUp
                Vector3 referenceVector = MathF.Abs(Vector3.Dot(localUp, Vector3.UnitY)) < 0.99f
                    ? Vector3.UnitY
                    : Vector3.UnitX;

                Vector3 tangentRight = Vector3.Normalize(Vector3.Cross(referenceVector, localUp));
                Vector3 tangentForward = Vector3.Cross(localUp, tangentRight);

                // Calculate direction vector from yaw and pitch (in radians)
                float pitchRad = MathF.PI / 180.0f * _pitch;
                float yawRad = MathF.PI / 180.0f * _yaw;

                Vector3 localDir = Vector3.Normalize(new Vector3(
                    MathF.Cos(yawRad) * MathF.Cos(pitchRad),
                    MathF.Sin(pitchRad),
                    MathF.Sin(yawRad) * MathF.Cos(pitchRad)
                ));

                // Transform local view direction to world space relative to planet surface
                Vector3 worldForward = Vector3.Normalize(
                    localDir.X * tangentRight +
                    localDir.Y * localUp +
                    localDir.Z * tangentForward
                );

                // --- 4. COMPUTE EXACT CAMERA & MOVEMENT AXES ---
                // Generate orthogonal Camera Right vector
                Vector3 cameraRight = Vector3.Normalize(Vector3.Cross(worldForward, localUp));

                // Real Up vector orthogonal to forward and right
                Vector3 cameraUp = Vector3.Cross(cameraRight, worldForward);

                // Set rotation matrix directly (Columns: Right, Up, -Forward)
                Matrix4x4 orientationMatrix = new Matrix4x4(
                    cameraRight.X, cameraRight.Y, cameraRight.Z, 0,
                    cameraUp.X, cameraUp.Y, cameraUp.Z, 0,
                   -worldForward.X, -worldForward.Y, -worldForward.Z, 0,
                    0, 0, 0, 1
                );

                transform.Rotation = Quaternion.CreateFromRotationMatrix(orientationMatrix);

                // --- 5. MOVEMENT RELATIVE TO CAMERA FRAME ---
                // Flatten forward movement vector onto the planet surface tangent plane
                Vector3 moveForward = Vector3.Normalize(Vector3.Cross(localUp, cameraRight));
                Vector3 moveRight = cameraRight;

                Vector3 moveDir = Vector3.Zero;

                if (Input.IsKeyDown(Key.W)) moveDir += moveForward;
                if (Input.IsKeyDown(Key.S)) moveDir -= moveForward;
                if (Input.IsKeyDown(Key.D)) moveDir += moveRight;
                if (Input.IsKeyDown(Key.A)) moveDir -= moveRight;
                if (Input.IsKeyDown(Key.Space)) moveDir += localUp;
                if (Input.IsKeyDown(Key.LeftCtrl)) moveDir -= localUp;

                if (moveDir != Vector3.Zero)
                {
                    transform.Position += (Vector3.Normalize(moveDir) * moveSpeed).ToDouble();
                    modified = true;
                }

                if (modified)
                {
                    entity.Modified<TransformComponent>();
                }
            });
    }
}
