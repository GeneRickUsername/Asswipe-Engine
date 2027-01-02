using System.Numerics;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Silk.NET.Input;
using Silk.NET.Maths;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Client.Systems;

public sealed partial class PlayerMovementSystem : EntitySystem
{
    [Dependency] private UI.Screens.UiScreenSystem _screens = default!;

    private float _yaw = -90.0f;
    private float _pitch = 0.0f;
    private const float Sensitivity = 0.1f;
    private bool _isCursorLocked = false;

    // Arch: Define declarative QueryDescriptions instead of World.Query<...>()
    private readonly QueryDescription _planetQueryDesc = new QueryDescription()
        .WithAll<PlanetComponent, TransformComponent>();

    // Characters with CombatMovement are driven by CombatMovementSystem (lanes, tank controls, wall runs) instead.
    private readonly QueryDescription _playerQueryDesc = new QueryDescription()
        .WithAll<PlayerComponent, TransformComponent>()
        .WithNone<CombatMovementComponent>();

    // Route execution to your standard Main phase in SystemRegistry
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    public override void RegisterSystem()
    {
        Input.SetCursorMode(EngineCursorMode.Normal);
    }

    public override void Update(float deltaTime)
    {
        // Menus/console may unlock the cursor behind our back; follow the real cursor state.
        _isCursorLocked = Input.CursorMode == EngineCursorMode.Raw;

        // --- TOGGLE CURSOR LOCK --- (a menu or editor that lets keys through has its own use for Escape)
        if (_screens.HasStarted && Input.IsWindowFocused && Input.IsKeyPressed(Key.Escape) && _screens.CurrentRoot == Entity.Null)
        {
            _isCursorLocked = !_isCursorLocked;
            Input.SetCursorMode(_isCursorLocked ? EngineCursorMode.Raw : EngineCursorMode.Normal);
        }

        if (!_isCursorLocked) return;

        float moveSpeed = 5.0f * deltaTime;

        // Arch query execution for player entities
        Core.World.Query(in _playerQueryDesc, (Entity entity, ref TransformComponent transform) =>
        {
            bool modified = false;
            Vector3D<double> playerPos = transform.WorldMatrix.GetTranslation();

            // --- 1. FIND NEAREST PLANET & COMPUTE UP VECTOR ---
            Vector3D<double> nearestPlanetPos = Vector3D<double>.Zero;
            double closestDistanceSq = double.MaxValue;
            bool planetFound = false;

            Core.World.Query(in _planetQueryDesc, (ref PlanetComponent planet, ref TransformComponent planetTransform) =>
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
                    localUp = Vector3.UnitY; // Fallback +Y if centered at planet core
                }
            }
            else
            {
                localUp = Vector3.UnitY; // Fallback to +Y axis (engine up) on non-planet maps (Arena, Shuttle, Station, Ring)
            }

            // --- 2. MOUSE LOOK ---
            Vector2 mouseDelta = Input.MouseDelta;

            if (mouseDelta.X != 0 || mouseDelta.Y != 0)
            {
                float xOffset = -mouseDelta.X * Sensitivity;
                float yOffset = -mouseDelta.Y * Sensitivity;

                _yaw += xOffset;
                _pitch = Math.Clamp(_pitch + yOffset, -89.0f, 89.0f);

                modified = true;
            }

            // --- 3. CONSTRUCT LOCAL TANGENT BASIS ON PLANET SURFACE ---
            Vector3 referenceVector = MathF.Abs(Vector3.Dot(localUp, Vector3.UnitY)) < 0.99f
                ? Vector3.UnitY
                : Vector3.UnitX;

            Vector3 tangentRight = Vector3.Normalize(Vector3.Cross(referenceVector, localUp));
            Vector3 tangentForward = Vector3.Cross(localUp, tangentRight);

            float pitchRad = MathF.PI / 180.0f * _pitch;
            float yawRad = MathF.PI / 180.0f * _yaw;

            Vector3 localDir = Vector3.Normalize(new Vector3(
                MathF.Cos(yawRad) * MathF.Cos(pitchRad),
                MathF.Sin(pitchRad),
                MathF.Sin(yawRad) * MathF.Cos(pitchRad)
            ));

            Vector3 worldForward = Vector3.Normalize(
                localDir.X * tangentRight +
                localDir.Y * localUp +
                localDir.Z * tangentForward
            );

            // --- 4. COMPUTE EXACT CAMERA & MOVEMENT AXES ---
            Vector3 cameraRight = Vector3.Normalize(Vector3.Cross(worldForward, localUp));
            Vector3 cameraUp = Vector3.Cross(cameraRight, worldForward);

            Matrix4x4 orientationMatrix = new Matrix4x4(
                cameraRight.X, cameraRight.Y, cameraRight.Z, 0,
                cameraUp.X, cameraUp.Y, cameraUp.Z, 0,
               -worldForward.X, -worldForward.Y, -worldForward.Z, 0,
                0, 0, 0, 1
            );

            transform.Rotation = Quaternion.CreateFromRotationMatrix(orientationMatrix);

            // --- 5. MOVEMENT RELATIVE TO CAMERA FRAME ---
            Vector3 moveForward = Vector3.Normalize(Vector3.Cross(localUp, cameraRight));
            Vector3 moveRight = cameraRight;

            Vector3 moveDir = Vector3.Zero;

            if (InputActions.IsDown(GameAction.MoveForward)) moveDir += moveForward;
            if (InputActions.IsDown(GameAction.MoveBack)) moveDir -= moveForward;
            if (InputActions.IsDown(GameAction.MoveRight)) moveDir += moveRight;
            if (InputActions.IsDown(GameAction.MoveLeft)) moveDir -= moveRight;
            if (InputActions.IsDown(GameAction.Jump)) moveDir += localUp;
            if (InputActions.IsDown(GameAction.FlyDown)) moveDir -= localUp;

            if (moveDir != Vector3.Zero)
            {
                transform.Position += (Vector3.Normalize(moveDir) * moveSpeed).ToDouble();
                modified = true;
            }

            if (modified)
                SetComponent(entity, transform);
        });
    }
}

