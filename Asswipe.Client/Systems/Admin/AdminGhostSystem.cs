using Asswipe.Shared.Systems.Movement;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Client.Systems.Movement;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using LiteNetLib;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Maps;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Admin;

/// <summary>
/// Who the player is: the <c>ghost</c>, <c>aghost</c>, <c>possess</c> and <c>respawn</c> commands. Ghosts fly with the
/// fly camera's controls; the admin ghost's hands use the ordinary Alt-click pickup and drop (with reach to anywhere)
/// and B opens its bag. Leaving a body leaves it in the world; becoming something else deletes the ghost.
/// Dying is the same as typing <c>ghost</c>. On a server the
/// commands only ask: the server decides and answers, and <see cref="Haunt"/> or <see cref="Enter"/> follows.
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
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private LooseBodySystem _bodies = default!;
    [Dependency] private BagGridSystem _bags = default!;
    [Dependency] private AdminSystem _admin = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;
    [Dependency] private SpawnMenuSystem _spawnMenu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => 5; // after the fly camera has moved

    private static readonly QueryDescription Ghosts = new QueryDescription().WithAll<GhostComponent, TransformComponent>();
    private static readonly QueryDescription AdminGhosts = new QueryDescription().WithAll<AdminGhostComponent, TransformComponent>();
    private static readonly QueryDescription Possessed = new QueryDescription().WithAll<PossessedComponent>();
    private static readonly QueryDescription Targets = new QueryDescription()
        .WithAll<SpawnedFromComponent, TransformComponent>()
        .WithNone<NotPossessableComponent, GhostComponent, GhostBodyComponent, ParentComponent, StoredMeshComponent>();

    /// <summary>How near (m) the middle of the view must pass to something to possess it.</summary>
    public const float PossessRadius = 0.8f;
    private const float OrbitDistance = 2.5f;
    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();
    private static readonly QueryDescription Cameras = new QueryDescription().WithAll<CameraComponent>();

    private readonly List<Entity> _suspended = new();
    private Entity _lent = Entity.Null;
    private Entity _editorFly = Entity.Null;
    private bool _altFreed;
    private object? _map;
    private Entity _body = Entity.Null, _orbit = Entity.Null, _died = Entity.Null;
    private bool _wasAdmin;
    private float _yaw, _pitch;
    private Vector3D<double> _lastSeen;

    public override void RegisterSystem()
    {
        Core.NetworkMessageManager.Subscribe<RoleRefusedMessage>((_, m) => LogWarning(m.Reason));
        _console.Commands.Register("ghost", "ghost", "Leave your body as a ghost: fly and look.", ctx => BecomeGhost(ctx, admin: false));
        _console.Commands.Register("aghost", "aghost", "Admins: become a ghost with hands (reach anything) and a 10x10 bag.", ctx => BecomeGhost(ctx, admin: true));
        _console.Commands.Register("bagspawn", "bagspawn <protoId> [count]", "As aghost: spawn prototype item(s) directly into your 10x10 AdminGhostBag.", BagSpawn);
        _console.Commands.Register("bagkit", "bagkit", "As aghost: fill your AdminGhostBag with board/wiring tools (screwdriver, soldering iron, wire, axle, board parts).", BagKit);
        _console.Commands.Register("possess", "possess", "As a ghost: take control of what is in the middle of your view.", Possess);
        _console.Commands.Register("respawn", "respawn", "Come back as a human body at the map's player spawn.", Respawn);
    }

    /// <summary>The admin ghost, or <see cref="Entity.Null"/>.</summary>
    public static Entity Find(World world)
    {
        var found = Entity.Null;
        world.Query(in AdminGhosts, (Entity e) => found = e);
        return found;
    }

    /// <summary>The ghost of either kind, or <see cref="Entity.Null"/>.</summary>
    public static Entity FindGhost(World world)
    {
        var found = Entity.Null;
        world.Query(in Ghosts, (Entity e) => found = e);
        return found;
    }

    private void BecomeGhost(ConsoleContext ctx, bool admin)
    {
        if (admin && !_admin.IsAdmin) { ctx.Error("Admins only."); return; }
        if (_network.IsConnected) { Ask(ctx, admin ? RoleRequest.AdminGhost : RoleRequest.Ghost); return; }
        var old = FindGhost(Core.World);
        if (old != Entity.Null && old.Has<AdminGhostComponent>() == admin) { ctx.Error("You already are one."); return; }
        if (!Haunt(admin, out var error)) { ctx.Error(error); return; }
        ctx.Success(admin
            ? "You are an admin ghost. Fly with the movement keys, hold Alt for the mouse (click to take or drop), B for the bag."
            : "You are a ghost. Fly with the movement keys.");
    }

    /// <summary>Leaves whatever the player is now for a new ghost where the view is.</summary>
    public bool Haunt(bool admin, out string error)
    {
        error = string.Empty;
        var at = View();
        var old = FindGhost(Core.World);
        if (old != Entity.Null) Dissolve(old);
        ReleaseBody();
        _aimCamera.Disable();
        _combatCamera.Deactivate();
        // Cameras already set aside stay remembered.
        Core.World.Query(in Cameras, (Entity e, ref CameraComponent c) =>
        {
            if (!c.IsActive) return;
            c.IsActive = false;
            _suspended.Add(e);
        });

        var ghost = Proto.SpawnFromPrototype(admin ? "AdminGhost" : "Ghost");
        if (ghost == Entity.Null) { RestoreCameras(); error = "The ghost prototype is missing."; return false; }
        Move(ghost, at.Position, at.Rotation);
        if (admin) GiveHands(ghost);
        _altFreed = false;
        _map = _maps.Current;
        Input.SetCursorMode(EngineCursorMode.Raw);
        return true;
    }

    /// <summary>
    /// An admin ghost for an editor: the editor flies it and looks through its own camera. It outlives the maps that are loaded, with all
    /// it holds, until <see cref="Return"/>.
    /// </summary>
    public Entity Lend()
    {
        Return();
        var old = FindGhost(Core.World);
        if (old != Entity.Null) Dissolve(old);
        ReleaseBody();
        var ghost = Proto.SpawnFromPrototype("AdminGhost");
        if (ghost == Entity.Null) return Entity.Null;
        RemoveComponent<CameraComponent>(ghost);
        RemoveComponent<PlayerComponent>(ghost);
        GiveHands(ghost);
        return _lent = ghost;
    }

    /// <summary>The editor is done with its ghost. What it held and had in its bag goes with it.</summary>
    public void Return()
    {
        if (_lent.IsAlive()) Dissolve(_lent);
        _lent = Entity.Null;
    }

    /// <summary>
    /// Spawns a live flyable AdminGhost inside an editor (e.g. Factory Floor) with floating hands, fly camera,
    /// and a 10x10 AdminGhostBag optionally pre-stocked with wiring/engineering tools.
    /// </summary>
    public Entity EnterEditorFlyGhost(Vector3D<double> position, Quaternion rotation, bool stockWiringKit = true)
    {
        LeaveEditorFlyGhost();
        var old = FindGhost(Core.World);
        if (old != Entity.Null) Dissolve(old);
        var ghost = Proto.SpawnFromPrototype("AdminGhost");
        if (ghost == Entity.Null) return Entity.Null;
        Move(ghost, position, rotation);
        GiveHands(ghost);
        if (stockWiringKit)
        {
            var bag = ghost.Get<AdminGhostComponent>().Bag;
            if (bag.IsAlive() && bag.Has<InventoryGridComponent>())
            {
                string[] starterTools =
                [
                    "Screwdriver", "SolderingIron", "WireCutters", "WireSpool", "Wrench",
                    "CircuitBoard", "BoardSource", "BoardAnd", "BoardOr", "BoardNot", "BoardLatch", "BoardActuator"
                ];
                foreach (var id in starterTools)
                {
                    if (!Proto.HasEntityPrototype(id)) continue;
                    var item = Proto.SpawnFromPrototype(id);
                    if (item.IsAlive() && !InsertIntoGhostBag(bag, item)) DespawnEntity(item);
                }
            }
        }
        _editorFly = ghost;
        _altFreed = false;
        Input.SetCursorMode(EngineCursorMode.Raw);
        return ghost;
    }

    /// <summary>Exits editor fly-ghost mode and despawns the temporary AdminGhost (items placed onto the stage stay).</summary>
    public void LeaveEditorFlyGhost()
    {
        if (_editorFly.IsAlive()) Dissolve(_editorFly);
        _editorFly = Entity.Null;
        _altFreed = false;
        Input.SetCursorMode(EngineCursorMode.Normal);
    }

    /// <summary>Opens or shuts the ghost's bag.</summary>
    public static void ToggleBag(Entity ghost)
    {
        var bag = ghost.Get<AdminGhostComponent>().Bag;
        if (!bag.IsAlive()) return;
        ref var grid = ref bag.Get<InventoryGridComponent>();
        grid.IsOpen = !grid.IsOpen;
    }

    /// <summary>The server's ids for our ghost and its bag, so items can be said to be in them.</summary>
    public void Adopt(uint ghostId, uint bagId)
    {
        var ghost = FindGhost(Core.World);
        Take(ghost, ghostId);
        if (ghost.Has<AdminGhostComponent>()) Take(ghost.Get<AdminGhostComponent>().Bag, bagId);

        void Take(Entity e, uint id)
        {
            if (id == 0 || !e.IsAlive()) return;
            _registry.Register(e, new NetEntity(id));
            AddComponent(e, new NetworkIdComponent { NetId = new NetEntity(id) });
        }
    }

    private TransformComponent View()
    {
        var at = new TransformComponent { Position = new Vector3D<double>(0, 2, 0), Rotation = Quaternion.Identity };
        Core.World.Query(in Cameras, (Entity e, ref CameraComponent c) =>
        {
            if (c.IsActive && e.Has<TransformComponent>()) at = e.Get<TransformComponent>();
        });
        return at;
    }

    private void GiveHands(Entity ghost)
    {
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
    }

    private void Possess(ConsoleContext ctx)
    {
        var ghost = FindGhost(Core.World);
        if (ghost == Entity.Null) { ctx.Error("Become a ghost first (ghost)."); return; }

        var eye = ghost.Get<TransformComponent>();
        Vector3 forward = Vector3.Transform(-Vector3.UnitZ, eye.Rotation);
        var target = Entity.Null;
        float best = PossessRadius;
        bool online = _network.IsConnected;
        Core.World.Query(in Targets, (Entity e, ref TransformComponent t) =>
        {
            if (online && !e.Has<NetworkIdComponent>()) return; // only what the server knows
            var middle = e.Has<CombatMovementComponent>() ? CombatMovementSystem.Above(e, 0.9f) : t.Position;
            Vector3 rel = (middle - eye.Position).ToFloat();
            if (Vector3.Dot(rel, forward) <= 0f) return;
            float miss = Vector3.Cross(forward, rel).Length();
            if (miss < best) (target, best) = (e, miss);
        });
        if (target == Entity.Null) { ctx.Error("Nothing in the middle of your view to possess."); return; }

        var name = target.Get<SpawnedFromComponent>().Prototype;
        if (online) { Ask(ctx, RoleRequest.Possess, target.Get<NetworkIdComponent>().NetId.Id); return; }
        if (!Enter(target, out var error)) ctx.Error(error);
        ctx.Success($"You are now {name}. Type ghost or aghost to leave it.");
    }

    /// <summary>Puts the player into an entity: what moves is steered, anything else gets a camera around it.</summary>
    public bool Enter(Entity target, out string error)
    {
        error = string.Empty;
        var ghost = FindGhost(Core.World);
        if (ghost != Entity.Null)
        {
            _wasAdmin = ghost.Has<AdminGhostComponent>();
            Dissolve(ghost);
        }
        ReleaseBody();
        AddComponent(target, new PossessedComponent());
        _body = target;
        _map = _maps.Current;
        _lastSeen = target.Get<TransformComponent>().Position;

        if (target.Has<CombatMovementComponent>())
        {
            ref var movement = ref target.Get<CombatMovementComponent>();
            movement.PlayerControlled = true;
            movement.Intent = default;
            RestoreCameras();
            if (target.Has<CharacterRigComponent>()) _aimCamera.Enable();
            else if (!_combatCamera.IsActive && !_combatCamera.Activate(out error)) return false;
            Input.SetCursorMode(EngineCursorMode.Normal);
        }
        else
        {
            // Nothing to walk with or see through: a camera circles it.
            _aimCamera.Disable();
            _combatCamera.Deactivate();
            Core.World.Query(in Cameras, (Entity e, ref CameraComponent c) =>
            {
                if (!c.IsActive) return;
                c.IsActive = false;
                _suspended.Add(e);
            });
            _orbit = Proto.SpawnFromPrototype("PossessCamera");
            (_yaw, _pitch) = (0f, -0.3f);
            Input.SetCursorMode(EngineCursorMode.Raw);
            Orbit();
        }
        return true;
    }

    /// <summary>Forgets ghost and body (the server's world is going away).</summary>
    public void Reset()
    {
        var ghost = FindGhost(Core.World);
        if (ghost != Entity.Null) Dissolve(ghost);
        ReleaseBody();
        RestoreCameras();
    }

    private void Ask(ConsoleContext ctx, RoleRequest request, uint target = 0)
    {
        if (!Send(request, target)) { ctx.Error("Not connected."); return; }
        ctx.Success("Asked the server.");
    }

    private bool Send(RoleRequest request, uint target = 0)
    {
        if (_network.Connection.ServerPeer is not { } peer) return false;
        Core.NetworkMessageManager.SendMessage(peer, new RoleRequestMessage { Request = request, Target = target }, DeliveryMethod.ReliableOrdered);
        return true;
    }

    private void Orbit()
    {
        if (!_orbit.IsAlive() || !_body.IsAlive()) return;
        if (Input.CursorMode == EngineCursorMode.Raw)
        {
            _yaw -= Input.MouseDelta.X * 0.003f;
            _pitch = Math.Clamp(_pitch - Input.MouseDelta.Y * 0.003f, -1.4f, 1.4f);
        }
        var turn = Quaternion.CreateFromYawPitchRoll(_yaw, _pitch, 0f);
        // Where it is in the world, even if something is holding it.
        var t = _body.Get<TransformComponent>();
        var at = _body.Has<ParentComponent>() ? t.WorldMatrix.GetTranslation() : t.Position;
        Move(_orbit, at - (Vector3.Transform(-Vector3.UnitZ, turn) * -OrbitDistance).ToDouble(), turn);
    }

    private void Respawn(ConsoleContext ctx)
    {
        if (_network.IsConnected) { Ask(ctx, RoleRequest.Respawn); return; }
        if (_maps.Current == null) { ctx.Error("No map is loaded."); return; }

        var ghost = FindGhost(Core.World);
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
        var possessed = new List<Entity>();
        Core.World.Query(in Possessed, (Entity e) => possessed.Add(e));
        foreach (var e in possessed) RemoveComponent<PossessedComponent>(e);
        _body = Entity.Null;
        if (_orbit != Entity.Null && _orbit.IsAlive()) DespawnEntity(_orbit);
        _orbit = Entity.Null;

        Core.World.Query(in Bodies, (Entity e) =>
        {
            ref var movement = ref e.Get<CombatMovementComponent>();
            if (!movement.PlayerControlled) return;
            movement.PlayerControlled = false;
            movement.Intent = default;
            if (e.Has<CombatActionComponent>()) e.Get<CombatActionComponent>().Intent = default;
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
        _registry.Unregister(ghost);
        if (!ghost.Has<AdminGhostComponent>())
        {
            DespawnEntity(ghost);
            return;
        }
        var parts = ghost.Get<AdminGhostComponent>();
        _registry.Unregister(parts.Bag);
        var hands = ghost.Get<GhostHandsComponent>();
        var position = ghost.Get<TransformComponent>().Position;
        // What the hands hold falls to the floor; what the bag holds goes with the ghost.
        foreach (var hand in new[] { hands.LeftHand, hands.RightHand })
        {
            var held = HandsSystem.Held(hand);
            if (held == Entity.Null || !_hands.LetGo(ghost, held)) continue;
            held.Get<TransformComponent>().Position = position;
            if (!_bodies.TryLoosen(held)) AddComponent(held, new FloorItemComponent { Falling = true, To = _gravity.Land(position), Gravity = 9.81f });
        }
        if (parts.Bag.IsAlive())
            foreach (var entry in parts.Bag.Get<InventoryGridComponent>().Entries?.ToArray() ?? [])
            {
                // What the server owns isn't ours to delete: it goes to the floor.
                var item = entry.Item;
                if (!item.Has<NetworkIdComponent>()) { DespawnEntity(item); continue; }
                _bags.Show(item);
                item.Get<TransformComponent>().Position = position;
                AddComponent(item, new FloorItemComponent { Falling = true, To = _gravity.Land(position), Gravity = 9.81f });
            }
        foreach (var e in new[] { parts.Bag, hands.LeftHand, hands.RightHand, hands.LeftGlove, hands.RightGlove, ghost })
            DespawnEntity(e);
    }

    /// <summary>While in a body: follow it, and be thrown out as a ghost if it is destroyed.</summary>
    private void Inhabit()
    {
        if (!ReferenceEquals(_map, _maps.Current))
        {
            ReleaseBody();
            RestoreCameras();
            return;
        }
        if (!_body.IsAlive())
        {
            if (_network.IsConnected)
            {
                _body = Entity.Null; // ask once
                Send(_wasAdmin ? RoleRequest.AdminGhost : RoleRequest.Ghost);
                return;
            }
            // The camera is gone with the body; start the ghost where it was last seen.
            var last = _lastSeen;
            if (Haunt(_wasAdmin, out var error)) Move(FindGhost(Core.World), last + new Vector3D<double>(0, 1.5, 0), Quaternion.Identity);
            else LogWarning(error);
            return;
        }
        _lastSeen = _body.Get<TransformComponent>().Position;
        Orbit();
    }

    /// <summary>A player whose body has died leaves it as a ghost, as the <c>ghost</c> command would. The body stays.</summary>
    private void LeaveTheDead()
    {
        bool online = _network.IsConnected;
        var dead = Entity.Null;
        Core.World.Query(in Bodies, (Entity e, ref CombatMovementComponent m) =>
        {
            if (m.PlayerControlled && e.Has<DeadComponent>() && (!online || e.Has<PredictedLocallyComponent>())) dead = e;
        });
        bool asked = dead == _died;
        _died = dead;
        if (dead == Entity.Null) return;
        if (online)
        {
            // Ask once; we stay in the body until the server answers.
            if (!asked) Send(RoleRequest.Ghost);
        }
        else if (!Haunt(admin: false, out var error)) LogWarning(error);
    }

    public override void Update(float deltaTime)
    {
        if (_body != Entity.Null) Inhabit();
        LeaveTheDead();
        var ghost = FindGhost(Core.World);
        if (ghost == Entity.Null) return;
        if (ghost != _lent && ghost != _editorFly && !ReferenceEquals(_map, _maps.Current))
        {
            // Leaving or changing the map ends the haunting.
            Dissolve(ghost);
            RestoreCameras();
            return;
        }

        if (!ghost.Has<AdminGhostComponent>()) return;
        var parts = ghost.Get<AdminGhostComponent>();
        var eye = ghost.Get<TransformComponent>();
        // Holding Interact (Alt), having the AdminGhostBag open, OR having the F7 Spawn Menu open/placing
        // unlocks the cursor so UI widgets, bags, and boards stay fully clickable.
        bool alt = InputActions.IsDown(GameAction.Interact);
        bool bagOpen = parts.Bag.IsAlive() && parts.Bag.Has<InventoryGridComponent>() && parts.Bag.Get<InventoryGridComponent>().IsOpen;
        bool wantCursor = alt || bagOpen || _spawnMenu.IsOpen || _spawnMenu.Placing;
        if (ghost == _lent) _altFreed = false; // the editor has the mouse
        else if (wantCursor && !_altFreed && Input.CursorMode == EngineCursorMode.Raw)
        {
            _altFreed = true;
            Input.SetCursorMode(EngineCursorMode.Normal);
        }
        else if (!wantCursor && _altFreed)
        {
            _altFreed = false;
            Input.SetCursorMode(EngineCursorMode.Raw);
        }
        if (!Input.IsKeyboardCapturedByUi && Input.IsKeyPressed(Key.B)) ToggleBag(ghost);

        var hands = ghost.Get<GhostHandsComponent>();
        // The bag rides along with the hands.
        foreach (var (hand, glove, index) in new[] { (hands.RightHand, hands.RightGlove, 0), (hands.LeftHand, hands.LeftGlove, 1) })
        {
            var (at, turn) = (GhostBodyComponent.HandAt(eye, index), eye.Rotation);
            // The hand in use is where the tool is.
            if (ghost.Has<GhostToolComponent>() && hand == HandsSystem.Active(ghost)) (at, turn) = (ghost.Get<GhostToolComponent>().At, ghost.Get<GhostToolComponent>().Turn);
            Move(hand, at, turn);
            Move(glove, at, turn);
        }
        Move(parts.Bag, eye.Position, eye.Rotation);
    }

    private void BagSpawn(ConsoleContext ctx)
    {
        var ghost = Find(Core.World);
        if (ghost == Entity.Null) { ctx.Error("Become an admin ghost first (aghost)."); return; }
        if (ctx.Args.Length < 1) { ctx.Error("Usage: bagspawn <prototypeId> [count]"); return; }
        string protoId = ctx.Args[0];
        int count = ctx.Args.Length >= 2 && int.TryParse(ctx.Args[1], out int c) ? Math.Clamp(c, 1, 20) : 1;
        if (!Proto.HasEntityPrototype(protoId)) { ctx.Error($"Unknown entity prototype '{protoId}'."); return; }
        var bag = ghost.Get<AdminGhostComponent>().Bag;
        if (!bag.IsAlive() || !bag.Has<InventoryGridComponent>()) { ctx.Error("AdminGhostBag missing."); return; }

        int added = 0;
        for (int i = 0; i < count; i++)
        {
            var item = Proto.SpawnFromPrototype(protoId);
            if (!item.IsAlive()) break;
            if (!InsertIntoGhostBag(bag, item))
            {
                DespawnEntity(item);
                break;
            }
            added++;
        }
        if (added > 0)
        {
            bag.Get<InventoryGridComponent>().IsOpen = true;
            ctx.Success($"Spawned {added}x {protoId} into AdminGhostBag.");
        }
        else ctx.Error($"AdminGhostBag has no free cells for '{protoId}'.");
    }

    private void BagKit(ConsoleContext ctx)
    {
        var ghost = Find(Core.World);
        if (ghost == Entity.Null) { ctx.Error("Become an admin ghost first (aghost)."); return; }
        var bag = ghost.Get<AdminGhostComponent>().Bag;
        if (!bag.IsAlive() || !bag.Has<InventoryGridComponent>()) { ctx.Error("AdminGhostBag missing."); return; }

        string[] kitIds =
        [
            "Screwdriver", "SolderingIron", "WireCutters", "WireSpool", "AxleRod",
            "CircuitBoard", "BoardSource", "BoardAnd", "BoardOr", "BoardNot", "BoardLatch",
            "BoardComparator", "BoardAmplifier", "BoardActuator", "BoardMotor", "Welder", "Wrench"
        ];
        int added = 0;
        foreach (var id in kitIds)
        {
            if (!Proto.HasEntityPrototype(id)) continue;
            var item = Proto.SpawnFromPrototype(id);
            if (!item.IsAlive()) continue;
            if (InsertIntoGhostBag(bag, item)) added++;
            else DespawnEntity(item);
        }
        bag.Get<InventoryGridComponent>().IsOpen = true;
        ctx.Success($"Loaded {added} wiring/engineering tools into AdminGhostBag (press B to toggle bag).");
    }

    private bool InsertIntoGhostBag(Entity bag, Entity item)
    {
        ref var grid = ref bag.Get<InventoryGridComponent>();
        var size = item.Has<ItemComponent>() ? item.Get<ItemComponent>() : new ItemComponent();
        for (int row = 0; row < grid.Height; row++)
        {
            for (int col = 0; col < grid.Width; col++)
            {
                if (grid.GridOf().Fits(col, row, size.CellsWide, size.CellsHigh) &&
                    grid.Insert(item, col, row, size.CellsWide, size.CellsHigh))
                {
                    _bags.Hide(item);
                    return true;
                }
            }
        }
        return false;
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
