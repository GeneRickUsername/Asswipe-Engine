using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Interaction;
using Asswipe.Shared.Furniture;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Furniture;
using Asswipe.Shared.Systems.Movement;
using LiteNetLib;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Furniture;

/// <summary>
/// The local player and chairs: walks up to one that was clicked and sits down, and gets up at a jump or a click on the chair (the move
/// keys stay free for what can be driven from it).
/// Online it asks the server for both. Whoever works at a machine from a chair leaves that first.
/// </summary>
public sealed partial class ChairUseSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -73; // like MachineApproachSystem: after the keys were read, before they are sent

    /// <summary>Farthest a chair can be to walk to it (m).</summary>
    private const float Farthest = 12f;
    /// <summary>Getting no nearer for this long (s) means something is in the way.</summary>
    private const float GiveUp = 1f;
    /// <summary>It slows down over the last of the way, and does not run there (m).</summary>
    private const float SlowWithin = 1.5f, WalkWithin = 2.5f;
    /// <summary>How long (s) to wait for the server before asking again.</summary>
    private const float AskAgain = 0.5f;

    private static readonly QueryDescription Seats = new QueryDescription().WithAll<ChairComponent, TransformComponent>();
    private static readonly QueryDescription Sitters = new QueryDescription().WithAll<SeatedComponent, CombatMovementComponent>();

    [Dependency] private ChairSystem _chairs = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;

    private readonly List<Entity> _scratch = new();
    private Entity _walker = Entity.Null, _chair = Entity.Null;
    private float _nearest, _stuck, _asked;
    private bool _keysUp;

    /// <summary>The chair the cursor's line hits first, and how far along it.</summary>
    public bool UnderCursor(Vector3D<double> origin, Vector3 dir, out Entity chair, out float distance)
    {
        var found = Entity.Null;
        float best = float.MaxValue;
        Core.World.Query(in Seats, (Entity e, ref ChairComponent c, ref TransformComponent t) =>
        {
            var center = (t.Position - origin).ToFloat() + Vector3.Transform(c.Center, t.Rotation);
            if (MapMath.RayBox(Vector3.Zero, dir, center, t.Rotation, c.Size * 0.5f, best, out float d, out _) && d < best) (best, found) = (d, e);
        });
        (chair, distance) = (found, best);
        return found != Entity.Null;
    }

    /// <summary>What a click on a chair does, and does it.</summary>
    [Event]
    public void OnAltClick(Entity<ChairComponent> ent, ref AltClickEvent ev)
    {
        if (ev.Handled || ev.LooseDrag) return;
        ev.Handled = true;
        ev.Result = $"   {Use(ev.Actor, ent.Owner, ev.Click)}";
    }

    public string Use(Entity body, Entity chair, bool click)
    {
        if (body.Has<SeatedComponent>() && body.Get<SeatedComponent>().Chair == chair)
        {
            if (ChairSystem.LimpOrDead(body)) return "can't act";
            if (click) Ask(body, Entity.Null);
            return "get up";
        }
        if (_chairs.Refusal(body, chair) is { } refusal) return refusal;
        string? reason = _chairs.WhyNot(body, chair);
        if (reason == null)
        {
            if (click) Ask(body, chair);
            return "sit down";
        }
        if (body.Get<CombatMovementComponent>().Mode is not (MovementMode.Free or MovementMode.Lane) || Way(body, chair).Length() > Farthest) return reason;
        if (click) (_walker, _chair, _nearest, _stuck, _keysUp) = (body, chair, float.MaxValue, 0f, false);
        return "walk to it";
    }

    public void Stop() => _walker = _chair = Entity.Null;

    /// <summary>The body is on its way to a chair.</summary>
    public bool Walking(Entity body) => _walker != Entity.Null && _walker == body;

    private void Ask(Entity body, Entity chair)
    {
        Stop();
        if (!_network.IsConnected)
        {
            if (chair == Entity.Null) _chairs.GetUp(body);
            else _chairs.Sit(body, chair);
            return;
        }
        if (_asked > 0f || _network.Connection.ServerPeer is not { } server) return;
        uint id = 0;
        if (chair != Entity.Null)
        {
            if (!_registry.TryGetNetId(chair, out var net)) return;
            id = net.Id;
        }
        _asked = AskAgain;
        Core.NetworkMessageManager.SendMessage(server, new ChairUseMessage { Chair = id }, DeliveryMethod.ReliableOrdered);
    }

    private static Vector3 Way(Entity body, Entity chair) =>
        Upright.Level((Chairs.Place(chair.Get<TransformComponent>(), chair.Get<ChairComponent>()) - body.Get<TransformComponent>().Position).ToFloat(), CombatMovementSystem.UpOf(body));

    public override void Update(float deltaTime)
    {
        _asked = MathF.Max(0f, _asked - deltaTime);
        if (_walker != Entity.Null && !Walk(deltaTime)) Stop();

        _scratch.Clear();
        Core.World.Query(in Sitters, (Entity e, ref CombatMovementComponent move) =>
        {
            if (move.PlayerControlled && (!e.Has<NetworkIdComponent>() || e.Has<PredictedLocallyComponent>())) _scratch.Add(e);
        });
        foreach (var e in _scratch)
            if (!Stay(e)) Ask(e, Entity.Null);
    }

    /// <summary>One frame in the chair. False when it gets up.</summary>
    private static bool Stay(Entity e)
    {
        if (ChairSystem.LimpOrDead(e)) return Chairs.Buckled(e);
        ref var intent = ref e.Get<CombatMovementComponent>().Intent;
        // The key that leaves a machine doesn't get up too.
        if (e.Has<BoardWorkerComponent>() || e.Has<MachineOperatorComponent>()) return true;
        if (intent.Jump) return false;
        intent = default;
        if (e.Has<CombatActionComponent>())
        {
            ref var combat = ref e.Get<CombatActionComponent>().Intent;
            combat.Attack = combat.AttackHeld = combat.Heavy = combat.Throw = combat.Block = combat.Grab = false;
        }
        return true;
    }

    private bool Walk(float dt)
    {
        if (!_walker.IsAlive() || _chairs.Refusal(_walker, _chair) != null) return false;
        ref var move = ref _walker.Get<CombatMovementComponent>();
        bool keys = move.Intent.Move != Vector2.Zero;
        if (move.Intent.Jump || move.Intent.Roll || keys && _keysUp || move.Mode is not (MovementMode.Free or MovementMode.Lane)) return false;
        _keysUp |= !keys;
        if (_chairs.WhyNot(_walker, _chair) == null)
        {
            move.Intent.Move = Vector2.Zero;
            Ask(_walker, _chair);
            return false;
        }

        Vector3 way = Way(_walker, _chair);
        float left = way.Length();
        _stuck += dt;
        if (left < _nearest - 0.03f) (_nearest, _stuck) = (left, 0f);
        if (_stuck > GiveUp) return false;
        move.Intent.Move = CombatMovementSystem.IntentToward(_walker, in move, way) * Math.Clamp(left / SlowWithin, 0.3f, 1f);
        move.Intent.Run &= left > WalkWithin;
        return true;
    }
}
