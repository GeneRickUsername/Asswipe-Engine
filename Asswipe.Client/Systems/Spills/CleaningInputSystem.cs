using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Spills;
using LiteNetLib;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Spills;

/// <summary>
/// Alt and the right mouse button draw the tool in hand over what the cursor is on. Alt-clicking a bucket with it wrings it
/// out or fills it. Online the server is asked to do it.
/// </summary>
public sealed class CleaningInputSystem : EntitySystem
{
    [Dependency] private AltClickSystem _clicks = default!;
    [Dependency] private CleaningSystem _cleaning = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -58; // after the clicks

    /// <summary>Seconds between strokes, how far (m) the cursor's line is followed, and the longest stroke (m).</summary>
    private const float Every = 0.1f, Far = 30f, Longest = 1f;
    /// <summary>Seconds for the hand to get to the tool's work or back.</summary>
    private const float HandSeconds = 0.2f;
    /// <summary>The shoulders over the feet, and how close to them the hand comes (m).</summary>
    private const float Shoulders = 1.3f, Closest = 0.35f;

    private Vector3? _from;
    private float _since;

    public override void Update(float deltaTime)
    {
        _cleaning.Runs = !_network.IsConnected;
        bool wants = InputActions.IsDown(GameAction.Interact) && InputActions.IsDown(GameAction.AimDownSights) && !Input.IsGameplayBlockedByUi && !Input.IsMouseCapturedByUi;
        var player = wants || _from != null ? _clicks.LocalPlayer() : Entity.Null;
        bool works = wants && player != Entity.Null && EditorViewport.TryMouseRay(out var origin, out var dir) && Draw(player, origin, dir, deltaTime);
        if (!works) _from = null;
        MoveHands(works ? player : Entity.Null, deltaTime);
    }

    /// <summary>Draws the held tool to where the line from the eye meets a surface. False: nothing to draw, or out of reach.</summary>
    public bool Draw(Entity player, Vector3D<double> eye, Vector3 dir, float deltaTime)
    {
        var hand = HandsSystem.Active(player);
        var tool = HandsSystem.Held(hand);
        if (tool == Entity.Null || !tool.Has<CleaningToolComponent>() || !player.Has<TransformComponent>() || HandReachSystem.Busy(player) || !ActRules.CanAct(player)) return false;
        if (Core.WorldQuery is not { } world || !world.RaycastWorld(eye.ToFloat(), dir, Far, out var hit)) return false;
        var kind = tool.Get<CleaningToolComponent>();
        Vector3 to = eye.ToFloat() + dir * hit.Distance, feet = player.Get<TransformComponent>().Position.ToFloat();
        if (Vector3.Distance(to, feet) > kind.Reach) return false;

        Vector3 up = feet + Vector3.UnitY * Shoulders - to;
        var at = (to + Vector3.Normalize(up) * MathF.Max(0f, MathF.Min(kind.Length, up.Length() - Closest))).ToDouble();
        if (!player.Has<CleaningStrokeComponent>()) AddComponent(player, new CleaningStrokeComponent());
        ref var stroke = ref player.Get<CleaningStrokeComponent>();
        (stroke.Hand, stroke.Target) = (hand, at);

        bool starts = _from == null;
        _since += deltaTime;
        if (!starts && _since < Every) return true;
        Vector3 from = _from ?? to;
        if (Vector3.Distance(from, to) > Longest) from = to;
        Send(tool, new CleaningStroke(from, to, hit.Normal, starts ? Every : MathF.Min(_since, Every * 2f), starts));
        (_from, _since) = (to, 0f);
        return true;
    }

    private void Send(Entity tool, in CleaningStroke stroke)
    {
        if (!_network.IsConnected) { _cleaning.Stroke(tool, stroke); return; }
        if (_network.Connection.ServerPeer is { } server && _registry.TryGetNetId(tool, out var id))
            Core.NetworkMessageManager.SendMessage(server, new CleaningStrokeMessage { Tool = id.Id, From = stroke.From, To = stroke.To, Normal = stroke.Normal, Starts = stroke.Starts }, DeliveryMethod.ReliableOrdered);
    }

    [Event]
    public void OnUse(Entity<FluidVesselComponent> target, ref ItemInteractionEvent ev)
    {
        if (ev.Handled || target.Owner != ev.Target || !ev.Tool.Has<FluidVesselComponent>()) return;
        if (!_network.IsConnected) { ev.Handled = _cleaning.Exchange(ev.Tool, ev.Target); return; }
        if (_network.Connection.ServerPeer is not { } server || !_registry.TryGetNetId(ev.Tool, out var tool) || !_registry.TryGetNetId(ev.Target, out var into)) return;
        Core.NetworkMessageManager.SendMessage(server, new VesselExchangeMessage { Tool = tool.Id, Target = into.Id }, DeliveryMethod.ReliableOrdered);
        ev.Handled = true;
    }

    private static readonly QueryDescription Drawing = new QueryDescription().WithAll<CleaningStrokeComponent>();

    private void MoveHands(Entity working, float deltaTime) =>
        Core.World.Query(in Drawing, (Entity e, ref CleaningStrokeComponent stroke) =>
            stroke.Weight = Math.Clamp(stroke.Weight + (e == working ? deltaTime : -deltaTime) / HandSeconds, 0f, 1f));
}
