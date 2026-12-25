using Asswipe.Client.Systems.Admin;
using Asswipe.Client.Systems.Cars;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Client.Systems.Machines;
using Asswipe.Client.Engine;
using Silk.NET.Input;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Furniture;
using Asswipe.Shared.Components.Hands;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Editor;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Economy;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Items;
using Asswipe.Shared.Machines;
using Silk.NET.Maths;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Services;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Components.Spills;
using LiteNetLib;

namespace Asswipe.Client.Systems.Inventory;

/// <summary>Alt-click interacts with loose items, machines and doors. Visible worn and held items use a timed reach.</summary>
public sealed class AltClickSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -59;

    /// <summary>How near (m) the cursor's line must pass to a worn slot to pick it.</summary>
    public const float WornRadius = 0.3f;

    /// <summary>How near (m) the cursor's line must pass to an item to pick it.</summary>
    public const float ClickRadius = 0.6f;

    /// <summary>This near (m) to an item's middle, the cursor means it and not what it lies on.</summary>
    private const float OnItem = 0.15f;

    private static readonly QueryDescription Players = new QueryDescription().WithAll<HandsComponent, CombatMovementComponent>();
    private static readonly QueryDescription FloorItems = new QueryDescription().WithAll<TransformComponent>().WithAny<FloorItemComponent, ItemComponent, ArmorPieceComponent, ContainerComponent>();

    [Dependency] private AttachedPickupSystem _attached = default!;
    [Dependency] private HandReachSystem _reach = default!;
    [Dependency] private WieldSystem _wield = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private MachineApproachSystem _approach = default!;
    [Dependency] private BoardToolSystem _boards = default!;
    [Dependency] private DoorSystem _doors = default!;
    [Dependency] private ChairUseSystem _chairs = default!;
    [Dependency] private DragInputSystem _drags = default!;
    [Dependency] private BlockGridSystem _blocks = default!;
    [Dependency] private CarTankSystem _tanks = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;

    internal Entity LocalPlayer()
    {
        // The admin ghost, while there is one, is who is clicking.
        Entity found = AdminGhostSystem.Find(Core.World);
        if (found != Entity.Null) return found;
        Core.World.Query(in Players, (Entity e, ref CombatMovementComponent m) =>
        {
            if (found == Entity.Null && m.PlayerControlled) found = e;
        });
        return found;
    }

    /// <summary>How near (m) a bag must be to a body to count as worn by it.</summary>
    public const float WornBagReach = 1.5f;
    /// <summary>How close (m) the cursor must pass to a body's centre line to pick it.</summary>
    public const float BodyClickRadius = 0.5f;
    /// <summary>How far (m) over the feet that is.</summary>
    private const float BodyMiddle = 0.9f;
    private static readonly QueryDescription Bags = new QueryDescription().WithAll<InventoryGridComponent, TransformComponent>().WithNone<CashBoxComponent>();
    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<HandsComponent, TransformComponent>();

    public bool Inspect;
    public string Hover = "Waiting for input";
    public string Last = "No click yet";
    public Vector3D<double>? Marker, LastMarker, Feet, RayPoint;
    public float Radius;
    public bool InRange;
    private Entity _pending = Entity.Null;

    [Event]
    public void OnAttachedResult(Entity actor, ref AttachedPickupResultEvent ev)
    {
        if (_pending != ev.Item || actor != LocalPlayer()) return;
        Last = Last.Replace("   started", ev.Taken ? "   done" : "   failed");
        _pending = Entity.Null;
    }

    private static string XYZ(Vector3D<double> p) => $"({p.X:F2}, {p.Y:F2}, {p.Z:F2})";

    public override void Update(float deltaTime)
    {
        bool switchHand = InputActions.IsPressed(GameAction.SwitchHand);
        bool alt = InputActions.IsDown(GameAction.Interact);
        bool click = alt && InputActions.IsPressed(GameAction.Attack);
        if (!switchHand && !InputActions.IsPressed(GameAction.Attack) && !Inspect) return;
        var player = LocalPlayer();
        // With an item up to the eyes, the mouse is for that alone.
        if (player != Entity.Null && CloseLookView.Active(player)) return;
        if (switchHand && player != Entity.Null) _hands.SwitchHand(player);
        // At a machine's board the pointer is free: a click there needs no Alt.
        bool atBoard = player != Entity.Null && player.Has<BoardWorkerComponent>();
        click |= atBoard && InputActions.IsPressed(GameAction.Attack);
        if (!click && !Inspect) return;

        if (click && player != Entity.Null) { _approach.Stop(player); _chairs.Stop(); }
        if (_pending != Entity.Null && (player == Entity.Null || !HandReachSystem.Busy(player)))
        {
            Last = Last.Replace("   started", "   cancelled");
            _pending = Entity.Null;
        }
        Marker = Feet = RayPoint = null;
        var mouse = Input.MousePosition;
        string input = $"Alt {(alt ? "down" : "up")}   pixel {mouse.X:F0}, {mouse.Y:F0}";
        if (Input.IsGameplayBlockedByUi || Input.IsMouseCapturedByUi) input += "   UI blocked";
        if (player == Entity.Null || !player.Has<TransformComponent>()) Hover = "No local player with hands";
        else
        {
            var hand = HandsSystem.Active(player);
            input += !HandsSystem.Valid(hand) ? "   no hand" :
                $"   active {(hand.Get<HandComponent>().Left ? "left" : "right")} #{hand.Id}";
            Feet = player.Get<TransformComponent>().Position;
            Radius = HandReachSystem.Config(player).Reach;
            var machine = MachineInteraction.Operating(Core.World, player);
            if (machine != Entity.Null)
            {
                Hover = $"Exit machine #{machine.Id}";
                if (click) MachineInteraction.Exit(Core.World, player);
            }
            else if (EditorViewport.TryMouseRay(out var origin, out var dir) && atBoard)
            {
                // With Alt or without, a click is for the board, and one that misses it does nothing: moving is what leaves.
                Hover = _boards.Use(player, origin, dir, click, out var work) ? work : "Not on the board: move to step back";
            }
            else if (EditorViewport.TryMouseRay(out origin, out dir))
            {
                Hover = Resolve(player, origin, dir, click);
                if (Marker is { } hit)
                    RayPoint = origin + dir.ToDouble() * Vector3.Dot((hit - origin).ToFloat(), dir);
            }
            else Hover = "No camera ray";
        }
        if (click || alt && Input.IsMouseButtonPressed(MouseButton.Left))
        {
            LastMarker = Marker;
            Last = click ? Hover : $"Input blocked or attack unbound   {input}";
        }
        Hover = $"{input}\n{Hover}";
    }

    // Both hover and click use this exact pick order. Hover never sends gameplay events.
    public string Resolve(Entity player, Vector3D<double> origin, Vector3 dir, bool click)
    {
        var feet = player.Get<TransformComponent>().Position;
        if (!ActRules.CanAct(player)) return "Can't act";
        var radius = HandReachSystem.Config(player).Reach;
        string Describe(string label, Vector3D<double> point)
        {
            Marker = point;
            InRange = (point - feet).Length <= radius;
            return $"{label}   {XYZ(point)}   {(point - feet).Length:F2}/{radius:F2} m";
        }

        var tool = HandsSystem.Held(HandsSystem.Active(player));
        string Use(Entity item, string label, PickupSource? source = null, int slot = -1)
        {
            label += $"   use #{tool.Id}";
            if (!InRange) return label + "   too far";
            if (HandReachSystem.Busy(player)) return label + "   busy";
            if (!click) return label;
            if (!_reach.Interact(player, item, source, slot)) return label + "   refused";
            _pending = item;
            return label + "   started";
        }

        bool ghost = player.Has<AdminGhostComponent>();
        // The ghost works on a board from where it is.
        if (ghost && _boards.Use(player, origin, dir, click, out var board)) return board;

        if (tool != Entity.Null && tool.Has<FluidVesselComponent>() && _blocks.Raycast(origin, dir, DoorRay, out var car, out var filler, out _) &&
            _tanks.At(car, filler) is var tank && tank != Entity.Null)
            return Use(tank, Describe($"Fuel tank #{tank.Id}", tank.Get<TransformComponent>().Position));

        bool picked = _attached.Pick(player, origin, dir, out var source, out var worn, out var pos, out float miss, out float depth);
        bool machined = MachineUnderCursor(player, origin, dir, out var machine, out float far);
        // A character steps up to it first. With a tool in hand it goes before what is worn.
        if (!ghost && _boards.UnderCursor(origin, dir, out var bay, out _, out float bayFar) && !(machined && machine != bay && far < bayFar) &&
            !(picked && tool == Entity.Null && miss <= AttachedPickupSystem.SlotRadius && depth < bayFar))
        {
            string label = Describe($"Board of machine #{bay.Id}", BoardBays.FrameOf(bay.Get<TransformComponent>(), bay.Get<BoardBayComponent>()).Center);
            if (!click) return label;
            return label + (_approach.Begin(player, bay, true, out var why) ? "   going to it" : $"   {why}");
        }
        // What nothing holds is slid around, not used.
        if (!ghost && _drags.UnderCursor(origin, dir, out var loose, out float looseFar) && !(machined && machine != loose && far < looseFar) &&
            !(player.Has<SeatedComponent>() && player.Get<SeatedComponent>().Chair == loose) &&
            !(picked && miss <= AttachedPickupSystem.SlotRadius && depth < looseFar))
        {
            var held = origin + (dir * looseFar).ToDouble();
            return Describe($"Loose #{loose.Id}", held) + $"   {_drags.Take(player, loose, held, click)}";
        }
        // A machine behind a body doesn't take the click from the belt that is in front of it.
        if (!ghost && machined &&
            !(picked && miss <= AttachedPickupSystem.SlotRadius && depth < far))
        {
            string label = Describe($"Machine #{machine.Id}", MachineInteraction.PickPoint(machine.Get<TransformComponent>(), machine.Get<MachineComponent>()));
            if (!click) return label;
            return label + (_approach.Begin(player, machine, false, out var reason) ? "   walking to it" : $"   {reason}");
        }

        Entity target = Entity.Null;
        float best = ClickRadius;
        Core.World.Query(in FloorItems, (Entity it, ref TransformComponent t) =>
        {
            Vector3 rel = (t.Position - origin).ToFloat();
            if (Vector3.Dot(rel, dir) < 0f) return;
            float miss = Vector3.Cross(dir, rel).Length();
            if (miss >= best || !_reach.Loose(it)) return;
            best = miss;
            target = it;
        });
        // A chair, unless the cursor is right on something that lies on it or that a body wears in front of it.
        if (!ghost && _chairs.UnderCursor(origin, dir, out var chair, out float chairFar) && !(target != Entity.Null && best <= OnItem) &&
            !(picked && miss <= AttachedPickupSystem.SlotRadius && depth < chairFar))
            return Describe($"Chair #{chair.Id}", origin + (dir * chairFar).ToDouble()) + $"   {_chairs.Use(player, chair, click)}";
        if (picked && (target == Entity.Null || miss <= best))
        {
            Marker = pos;
            double distance = HandReachSystem.AttachedDistance(player, pos);
            InRange = HandReachSystem.CloseEnough(player, source, pos);
            string name = worn.Has<WeaponItemComponent>() ? worn.Get<WeaponItemComponent>().Weapon : source.Slot?.Name ?? "Item";
            if (source.Action == PickupAction.Wear)
                return Use(player, $"Wear on {tool.Get<ArmorPieceComponent>().Socket}   {XYZ(pos)}", source);
            if (worn.Has<ArmorPieceComponent>()) name = worn.Has<InventoryGridComponent>() ? "Bag" : worn.Get<ArmorPieceComponent>().Name;
            if (source is { Action: PickupAction.UseWorn, Slot: { } into }) name += $" / {into.Name}";
            if (tool != Entity.Null) return Use(worn, $"{name} #{worn.Id}   {XYZ(pos)}", source);
            string action = source.Action switch
            {
                PickupAction.Open => "open",
                PickupAction.RemoveWear => "remove",
                _ when source.FromHand && source.Owner == player => "transfer",
                _ => "retrieve"
            };
            string mode = source.Owner == player ? action : $"{action} / pickpocket #{source.Owner.Id}" +
                (AttachedPickupSystem.InActiveHand(source, worn) ? $" (+{ItemContests.ActiveHandBonus})" : "");
            string label = $"{name} #{worn.Id}   {XYZ(pos)}   {distance:F2}/{radius:F2} m   {mode}";
            if (!InRange) return label + "   too far";
            if (HandReachSystem.Busy(player)) return label + "   busy";
            if (_hands.FreeHands(player) == 0) return label + "   full";
            if (!click) return label;
            if (!_reach.Grab(player, worn, source)) return label + "   refused";
            _pending = worn;
            return label + "   started";
        }
        if (target != Entity.Null)
        {
            var point = target.Get<TransformComponent>().Position;
            string name = target.Has<WeaponItemComponent>() ? target.Get<WeaponItemComponent>().Weapon : "Item";
            string label = Describe($"{name} #{target.Id}", point);
            if (tool != Entity.Null) return Use(target, label, slot: _attached.FreeSlot(target, tool, origin, dir));
            if ((point - feet).Length > radius) return label + "   out of reach";
            if (HandReachSystem.Busy(player)) return label + "   reaching already";
            int free = _hands.FreeHands(player);
            if (free == 0) return label + "   hands full";
            if (!click) return label + $"   free hands {free}";
            return label + (_reach.Grab(player, target) ? "   pickup started" : "   grip refused");
        }
        if (WornSlotUnderCursor(player, origin, dir, out int index, out var socket))
        {
            var slot = player.Get<HolsterComponent>().Slots[index];
            string label = Describe($"Slot {slot.Name}", socket);
            if (!_wield.IsArmed(player)) return label + "   empty slot";
            if (click) _wield.RequestStow(player);
            return label + (click ? "   stow requested" : "   stow");
        }
        if (BagUnderCursor(origin, dir, out var bag) && !(player.Has<AdminGhostComponent>() && player.Get<AdminGhostComponent>().Bag == bag))
            return Describe($"Bag #{bag.Id}", bag.Get<TransformComponent>().Position) + "   no visible item";
        if (BodyUnderCursor(player, origin, dir, out var body))
            return Describe($"Body #{body.Id}", CombatMovementSystem.Above(body, BodyMiddle)) + "   no visible item";
        if (DoorUnderCursor(player, origin, dir, click, out var door)) return door;
        if (!GroundUnderCursor(player, origin, dir, out var ground)) return "No target or ground intersection";
        string floor = Describe("Ground", ground);
        if ((ground - feet).Length > radius) return floor + "   out of reach";
        if (HandReachSystem.Busy(player)) return floor + "   reaching already";
        if (HandsSystem.Held(HandsSystem.Active(player)) == Entity.Null) return floor + "   active hand empty";
        if (!click) return floor + "   drop";
        return floor + (_reach.DropHeld(player, ground) ? "   drop started" : "   drop refused");
    }

    /// <summary>Opens or shuts the door the cursor is on. Online the server is asked to.</summary>
    private bool DoorUnderCursor(Entity player, Vector3D<double> origin, Vector3 dir, bool click, out string label)
    {
        label = "";
        // From level with the player on: an open door between the camera and their back isn't meant.
        Vector3 along = Upright.Level(dir, CombatMovementSystem.UpOf(player));
        if (along.LengthSquared() > 1e-4f)
            origin += dir.ToDouble() * Math.Max(0f, Vector3.Dot((player.Get<TransformComponent>().Position - origin).ToFloat(), along) / along.LengthSquared());
        if (player.Has<AdminGhostComponent>() || !_blocks.Raycast(origin, dir, DoorRay, out var grid, out var cell, out _, shutDoors: true) ||
            !_doors.TryDoor(grid, cell, out bool open)) return false;
        Marker = _doors.PointOf(grid, cell);
        InRange = _doors.InReach(player, grid, cell);
        label = $"Door   {(open ? "shut" : "open")}";
        if (!InRange) label += "   too far";
        else if (click && !_network.IsConnected) label += _doors.Use(grid, cell, !open) ? "   done" : "   failed";
        else if (click && _network.Connection.ServerPeer is { } server && _registry.TryGetNetId(grid, out var id))
        {
            Core.NetworkMessageManager.SendMessage(server, new DoorUseMessage { GridNetId = id.Id, Cell = cell, Open = !open }, DeliveryMethod.ReliableOrdered);
            label += "   asked";
        }
        return true;
    }

    /// <summary>How far (m) a ghost finds the ground.</summary>
    private const float GhostRay = 2000f;

    /// <summary>How far (m) the cursor's line is followed to find a door.</summary>
    private const float DoorRay = 30f;

    private static readonly QueryDescription MachineQuery = new QueryDescription().WithAll<MachineComponent, TransformComponent>();

    /// <summary>The machine whose panel the cursor's line passes closest to (within its pick radius) and that the player may operate.</summary>
    private bool MachineUnderCursor(Entity player, Vector3D<double> origin, Vector3 dir, out Entity machine, out float distance)
    {
        Entity found = Entity.Null;
        float best = float.MaxValue, depth = float.MaxValue;
        Core.World.Query(in MachineQuery, (Entity e, ref MachineComponent m, ref TransformComponent t) =>
        {
            Vector3 rel = (MachineInteraction.PickPoint(in t, in m) - origin).ToFloat();
            if (Vector3.Dot(rel, dir) < 0f) return;
            float miss = Vector3.Cross(dir, rel).Length();
            if (miss <= m.PickRadius && miss < best) { best = miss; found = e; depth = Vector3.Dot(rel, dir); }
        });
        machine = found;
        distance = depth;
        return found != Entity.Null;
    }

    private bool BagUnderCursor(Vector3D<double> origin, Vector3 dir, out Entity bag)
    {
        Entity found = Entity.Null;
        float best = ClickRadius;
        Core.World.Query(in Bags, (Entity b, ref TransformComponent t) =>
        {
            Vector3 rel = (t.Position - origin).ToFloat();
            if (Vector3.Dot(rel, dir) < 0f) return;
            float miss = Vector3.Cross(dir, rel).Length();
            if (miss < best) { best = miss; found = b; }
        });
        bag = found;
        return found != Entity.Null;
    }

    /// <summary>The nearest other body the cursor's line passes close to, within arm's reach of the player.</summary>
    private bool BodyUnderCursor(Entity player, Vector3D<double> origin, Vector3 dir, out Entity body)
    {
        Entity found = Entity.Null;
        float best = BodyClickRadius;
        var self = player.Get<TransformComponent>().Position;
        Core.World.Query(in Bodies, (Entity b, ref TransformComponent t) =>
        {
            if (b == player || (t.Position - self).Length > WornBagReach) return;
            Vector3 rel = (CombatMovementSystem.Above(b, BodyMiddle) - origin).ToFloat();
            if (Vector3.Dot(rel, dir) < 0f) return;
            float miss = Vector3.Cross(dir, rel).Length();
            if (miss < best) { best = miss; found = b; }
        });
        body = found;
        return found != Entity.Null;
    }


    /// <summary>Where the cursor's line meets the ground (the plane at the feet), within arm's reach of the player.</summary>
    private bool GroundUnderCursor(Entity player, Vector3D<double> origin, Vector3 dir, out Vector3D<double> point)
    {
        point = default;
        if (!player.Has<TransformComponent>()) return false;
        // A ghost has no feet: whatever the cursor is on is where it puts things.
        if (player.Has<AdminGhostComponent>() && Core.WorldQuery.RaycastWorld(origin, dir, GhostRay, out var hit))
        {
            point = origin + dir.ToDouble() * hit.Distance;
            return true;
        }
        Vector3 up = CombatMovementSystem.UpOf(player);
        float down = -Vector3.Dot(dir, up);
        if (down < 1e-3f) return false;
        var feet = player.Get<TransformComponent>().Position;
        if (player.Has<AdminGhostComponent>()) feet.Y = 0; // a ghost has no feet: the floor
        double t = Vector3D.Dot(origin - feet, up.ToDouble()) / down;
        if (t <= 0) return false;
        point = origin + dir.ToDouble() * t;
        return true;
    }

    private bool WornSlotUnderCursor(Entity player, Vector3D<double> origin, Vector3 dir, out int slotIndex, out Vector3D<double> socket)
    {
        socket = default;
        slotIndex = -1;
        if (!player.Has<HolsterComponent>() || !player.Has<TransformComponent>()) return false;
        var rot = player.Get<TransformComponent>().Rotation;
        var slots = player.Get<HolsterComponent>().Slots;
        float best = WornRadius;
        for (int i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            if (!Asswipe.Client.Systems.Combat.HolsterSystem.TryBone(player, string.IsNullOrWhiteSpace(slot.Bone) ? "hips" : slot.Bone, out var bone)) continue;
            var at = SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation() + Vector3.Transform(slot.Position, rot).ToDouble();
            Vector3 rel = (at - origin).ToFloat();
            if (Vector3.Dot(rel, dir) < 0f) continue;
            float miss = Vector3.Cross(dir, rel).Length();
            if (miss < best) { best = miss; slotIndex = i; socket = at; }
        }
        return slotIndex >= 0;
    }

}
