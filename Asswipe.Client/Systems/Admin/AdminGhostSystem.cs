using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Movement;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Admin;

/// <summary>
/// The <c>aghost</c> and <c>respawn</c> commands. The ghost flies with the fly camera's controls; its hands use the
/// ordinary Alt-click pickup and drop (with reach to anywhere) and B opens its bag. Offline only.
/// </summary>
public sealed class AdminGhostSystem : EntitySystem
{
    [Dependency] private DevConsoleSystem _console = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private AimCameraSystem _aimCamera = default!;
    [Dependency] private CombatCameraSystem _combatCamera = default!;
    [Dependency] private SinglePlayerSystem _singlePlayer = default!;
    [Dependency] private HandsSystem _hands = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => 5; // after the fly camera has moved

    private static readonly QueryDescription Ghosts = new QueryDescription().WithAll<AdminGhostComponent, TransformComponent>();
    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();
    private static readonly QueryDescription Cameras = new QueryDescription().WithAll<CameraComponent>();

    private readonly List<Entity> _suspended = new();
    private bool _altFreed;
    private object? _map;

    public override void RegisterSystem()
    {
        _console.Commands.Register("aghost", "aghost", "Leave your body as an admin ghost: fly, reach anything, carry a 10x10 bag.", BecomeGhost);
        _console.Commands.Register("respawn", "respawn", "Come back as a human body at the map's player spawn.", Respawn);
    }

    /// <summary>The ghost, or <see cref="Entity.Null"/>.</summary>
    public static Entity Find(World world)
    {
        var found = Entity.Null;
        world.Query(in Ghosts, (Entity e) => found = e);
        return found;
    }

    private void BecomeGhost(ConsoleContext ctx)
    {
        if (_network.IsConnected) { ctx.Error("The admin ghost only works offline."); return; }
        if (Find(Core.World) != Entity.Null) { ctx.Error("You are already a ghost."); return; }

        // Start where the view is.
        var at = new TransformComponent { Position = new Vector3D<double>(0, 2, 0), Rotation = Quaternion.Identity };
        Core.World.Query(in Cameras, (Entity e, ref CameraComponent c) =>
        {
            if (c.IsActive && e.Has<TransformComponent>()) at = e.Get<TransformComponent>();
        });
        ReleaseBody();
        _aimCamera.Disable();
        _combatCamera.Deactivate();
        _suspended.Clear();
        Core.World.Query(in Cameras, (Entity e, ref CameraComponent c) =>
        {
            if (!c.IsActive) return;
            c.IsActive = false;
            _suspended.Add(e);
        });

        var ghost = Proto.SpawnFromPrototype("AdminGhost");
        if (ghost == Entity.Null) { RestoreCameras(); ctx.Error("No 'AdminGhost' prototype."); return; }
        Move(ghost, at.Position, at.Rotation);

        var parts = new AdminGhostComponent
        {
            Bag = Proto.SpawnFromPrototype("AdminGhostBag")
        };
        var hands = new GhostHandsComponent
        {
            LeftHand = SpawnEntity(), RightHand = SpawnEntity(),
            LeftGlove = Proto.SpawnFromPrototype("AdminGhostGlove"), RightGlove = Proto.SpawnFromPrototype("AdminGhostGlove")
        };
        foreach (var (hand, left) in new[] { (hands.LeftHand, true), (hands.RightHand, false) })
        {
            AddComponent(hand, new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One });
            AddComponent(hand, new HandComponent { Left = left });
        }
        ghost.Get<AdminGhostComponent>() = parts;
        AddComponent(ghost, hands);
        AddComponent(ghost, new HandsComponent { Hands = new[] { hands.RightHand, hands.LeftHand } });
        AddComponent(ghost, new ActiveHandComponent { Hand = hands.RightHand });
        _altFreed = false;
        _map = _maps.Current;
        Input.SetCursorMode(EngineCursorMode.Raw);
        ctx.Success("You are a ghost. Fly with the movement keys, hold Alt for the mouse (click to take or drop), B for the bag.");
    }

    private void Respawn(ConsoleContext ctx)
    {
        if (_network.IsConnected) { ctx.Error("Respawn only works offline."); return; }
        if (_maps.Current == null) { ctx.Error("No map is loaded."); return; }

        var ghost = Find(Core.World);
        if (ghost != Entity.Null) Dissolve(ghost);
        ReleaseBody();
        _aimCamera.Disable();
        RestoreCameras();
        if (!_singlePlayer.SpawnBody(out var error)) { ctx.Error(error); return; }
        ctx.Success("Respawned.");
    }

    /// <summary>Whatever body is being steered stays where it is, unsteered.</summary>
    private void ReleaseBody()
    {
        Core.World.Query(in Bodies, (Entity e) =>
        {
            ref var movement = ref e.Get<CombatMovementComponent>();
            if (!movement.PlayerControlled) return;
            movement.PlayerControlled = false;
            movement.Intent = default;
        });
    }

    private void RestoreCameras()
    {
        foreach (var e in _suspended)
            if (e.IsAlive() && e.Has<CameraComponent>()) e.Get<CameraComponent>().IsActive = true;
        _suspended.Clear();
    }

    private void Dissolve(Entity ghost)
    {
        var parts = ghost.Get<AdminGhostComponent>();
        var hands = ghost.Get<GhostHandsComponent>();
        var position = ghost.Get<TransformComponent>().Position;
        // What the hands hold falls to the floor; what the bag holds goes with the ghost.
        foreach (var hand in new[] { hands.LeftHand, hands.RightHand })
        {
            var held = HandsSystem.Held(hand);
            if (held == Entity.Null || !_hands.LetGo(ghost, held)) continue;
            held.Get<TransformComponent>().Position = position;
            AddComponent(held, new FloorItemComponent { Falling = true, Ground = 0, Gravity = 9.81f });
        }
        if (parts.Bag.IsAlive())
            foreach (var entry in parts.Bag.Get<InventoryGridComponent>().Entries?.ToArray() ?? [])
                DespawnEntity(entry.Item);
        foreach (var e in new[] { parts.Bag, hands.LeftHand, hands.RightHand, hands.LeftGlove, hands.RightGlove, ghost })
            DespawnEntity(e);
    }

    public override void Update(float deltaTime)
    {
        var ghost = Find(Core.World);
        if (ghost == Entity.Null) return;
        if (!ReferenceEquals(_map, _maps.Current))
        {
            // Leaving or changing the map ends the haunting.
            Dissolve(ghost);
            RestoreCameras();
            return;
        }

        var parts = ghost.Get<AdminGhostComponent>();
        var eye = ghost.Get<TransformComponent>();
        // Holding Interact (Alt) lends the mouse to the cursor, so things can be clicked without stopping to unlock it.
        bool alt = InputActions.IsDown(GameAction.Interact);
        if (alt && !_altFreed && Input.CursorMode == EngineCursorMode.Raw)
        {
            _altFreed = true;
            Input.SetCursorMode(EngineCursorMode.Normal);
        }
        else if (!alt && _altFreed)
        {
            _altFreed = false;
            Input.SetCursorMode(EngineCursorMode.Raw);
        }
        if (!Input.IsKeyboardCapturedByUi && Input.IsKeyPressed(Key.B) && parts.Bag.IsAlive())
        {
            ref var grid = ref parts.Bag.Get<InventoryGridComponent>();
            grid.IsOpen = !grid.IsOpen;
        }

        var hands = ghost.Get<GhostHandsComponent>();
        // The hands float low in front of the camera (which looks down -Z); the bag rides along.
        foreach (var (hand, glove, side) in new[] { (hands.LeftHand, hands.LeftGlove, -1f), (hands.RightHand, hands.RightGlove, 1f) })
        {
            var at = eye.Position + Vector3.Transform(new Vector3(0.28f * side, -0.22f, -0.6f), eye.Rotation).ToDouble();
            Move(hand, at, eye.Rotation);
            Move(glove, at, eye.Rotation);
        }
        Move(parts.Bag, eye.Position, eye.Rotation);
    }

    private void Move(Entity e, Vector3D<double> position, Quaternion rotation)
    {
        if (!e.IsAlive() || !e.Has<TransformComponent>()) return;
        var t = e.Get<TransformComponent>();
        t.Position = position;
        t.Rotation = rotation;
        t.WorldMatrix = t.LocalMatrix;
        SetComponent(e, t);
    }
}
