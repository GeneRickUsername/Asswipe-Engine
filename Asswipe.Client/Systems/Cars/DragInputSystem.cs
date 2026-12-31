using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Furniture;
using Asswipe.Client.Systems.Hands;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Interaction;
using Asswipe.Shared.Items;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Movement;
using LiteNetLib;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Cars;

/// <summary>
/// Alt and the left mouse button on a loose chair or machine take hold of it: while they stay down it slides to where the cursor points.
/// A short click on a loose chair still sits down on it. Online the server does the sliding (<see cref="DragSystem"/>).
/// </summary>
public sealed partial class DragInputSystem : EntitySystem
{
    [Dependency] private DragSystem _drags = default!;
    [Dependency] private MendSystem _mending = default!;
    [Dependency] private ChairUseSystem _chairs = default!;
    [Dependency] private WorkingHandSystem _working = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -58; // right after the clicks

    /// <summary>A press shorter than this (s) is a click, and the seconds between messages.</summary>
    private const float Click = 0.2f, Every = 0.05f;

    private Entity _by = Entity.Null, _thing = Entity.Null;
    private Vector3 _grab;
    private float _held, _unsent;

    /// <summary>What someone has hold of.</summary>
    public Entity Held => _thing;

    /// <summary>The loose chair or machine the cursor's line hits first, and how far along it.</summary>
    public bool UnderCursor(Vector3D<double> origin, Vector3 dir, out Entity thing, out float distance)
    {
        var (found, best) = (Entity.Null, float.MaxValue);
        // Something bolted down in front of it is what is meant.
        foreach (var e in _mending.Things()) if (MendSystem.Hit(e, origin, dir) is { } far && far < best) (found, best) = (e, far);
        (thing, distance) = (found, best);
        return found != Entity.Null && CarFixtureSystem.Loose(found);
    }

    /// <summary>What a press there does, and does it.</summary>
    [Event]
    public void OnAltClick(Entity target, ref AltClickEvent ev)
    {
        if (ev.Handled || !ev.LooseDrag) return;
        ev.Handled = true;
        ev.Result = $"   {Take(ev.Actor, target, ev.HitPoint, ev.Click)}";
    }

    public string Take(Entity player, Entity thing, Vector3D<double> point, bool click)
    {
        var grab = Vector3.Transform((point - thing.Get<TransformComponent>().Position).ToFloat(), Quaternion.Conjugate(thing.Get<TransformComponent>().Rotation));
        if (HandReachSystem.Busy(player)) return "busy";
        if (_drags.Refusal(player, thing, grab) is { } reason) return reason;
        if (click) (_by, _thing, _grab, _held, _unsent) = (player, thing, grab, 0f, Every);
        return "slide it";
    }

    public override void Update(float deltaTime)
    {
        if (_thing == Entity.Null) return;
        bool down = InputActions.IsDown(GameAction.Interact) && Input.IsMouseButtonDown(Silk.NET.Input.MouseButton.Left) && !Input.IsGameplayBlockedByUi;
        bool there = SkeletonHierarchy.IsAlive(_by) && SkeletonHierarchy.IsAlive(_thing);
        if (!down || !there || !CarFixtureSystem.Loose(_thing))
        {
            if (there && _held < Click && _thing.Has<ChairComponent>()) _chairs.Use(_by, _thing, true);
            LetGo();
            return;
        }
        _held += deltaTime;
        if (_held < Click || !EditorViewport.TryMouseRay(out var origin, out var dir)) return;
        var t = _thing.Get<TransformComponent>();
        var held = t.Position + Vector3.Transform(_grab, t.Rotation).ToDouble();
        if (HandsSystem.Active(_by) is var hand && HandsSystem.Valid(hand)) _working.Reach(_by, hand, held, 0f);
        _unsent += deltaTime;
        if (_unsent < Every) return;
        _unsent = 0f;
        Send(Target(_by, origin, dir, held));
    }

    /// <summary>Where the cursor points at the height it is held, from the feet of whoever holds it.</summary>
    public static Vector3 Target(Entity by, Vector3D<double> origin, Vector3 dir, Vector3D<double> held)
    {
        var feet = by.Get<TransformComponent>().Position;
        Vector3 up = CombatMovementSystem.UpOf(by);
        float down = Vector3.Dot(dir, up), far = MathF.Abs(down) > 0.05f ? Vector3.Dot((held - origin).ToFloat(), up) / down : -1f;
        // Looking along the floor there is no such point: then straight ahead, as far off as it is.
        if (far <= 0f) far = (held - origin).ToFloat().Length();
        Vector3 to = (origin - feet).ToFloat() + dir * far;
        float reach = (float)ItemPlacements.ReachOf(by);
        return to.Length() > reach ? to * (reach / to.Length()) : to;
    }

    private void Send(Vector3 to)
    {
        if (!_network.IsConnected)
        {
            if (_drags.Drag(_by, _thing, _grab, to) != null) _thing = Entity.Null;
            return;
        }
        if (_network.Connection.ServerPeer is { } server && _registry.TryGetNetId(_thing, out var id))
            Core.NetworkMessageManager.SendMessage(server, new DragMessage { Thing = id.Id, Grab = _grab, To = to }, DeliveryMethod.ReliableOrdered);
    }

    private void LetGo()
    {
        if (_held >= Click)
        {
            if (!_network.IsConnected) _drags.Release(_by);
            else if (_network.Connection.ServerPeer is { } server) Core.NetworkMessageManager.SendMessage(server, new DragMessage(), DeliveryMethod.ReliableOrdered);
        }
        _by = _thing = Entity.Null;
    }
}
