using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Building;
using Asswipe.Shared.Components.Economy;
using Asswipe.Shared.Systems.Economy;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Data.Items;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Building;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Building;
using Asswipe.Shared.Systems.Gravity;
using LiteNetLib;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Building;

/// <summary>
/// Holding Alt and the right mouse button builds with what is in hand on what the cursor is on, or takes that apart. One
/// press is one step: the next needs a new press, except that a torch can go on along a seam. Online the server is asked to do it.
/// </summary>
public sealed class BuildInputSystem : EntitySystem
{
    [Dependency] private AltClickSystem _clicks = default!;
    [Dependency] private BuildingSystem _building = default!;
    [Dependency] private BuildStockSystem _stock = default!;
    [Dependency] private CoinStackSystem _coins = default!;
    [Dependency] private HandReachSystem _reach = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private LooseBodySystem _bodies = default!;
    [Dependency] private SurgeryInputSystem _surgery = default!;
    [Dependency] private WorkingHandSystem _working = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -57; // after the clicks

    /// <summary>Seconds between messages, how far (m) the cursor's line is followed, and how far tools stick out of a hand (m).</summary>
    private const float Every = 0.1f, Far = 30f, Tool = 0.25f;
    /// <summary>Seconds the result of a step stays on screen.</summary>
    private const float ResultSeconds = 2.5f;

    private static readonly QueryDescription Parts = new QueryDescription().WithAll<TransformComponent>().WithAny<BuildMaterialComponent, BuildPartComponent>();

    /// <summary>How the part in hand is held: 0 flat, 1 upright.</summary>
    public int Turn;
    /// <summary>The step this press has finished. Only more of the same seam can follow it.</summary>
    private BuildMove? _done;
    private float _unsent;
    /// <summary>How the last step came out, and how much longer (s) to say so.</summary>
    private string _result = "";
    private float _resultFor;
    private Entity _hint = Entity.Null;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<BuildResultMessage>((_, m) => Tell(m.Ruined ? null : m.Quality));

    /// <summary>Says how a step came out, unless it is as anyone would expect.</summary>
    private void Tell(int? quality)
    {
        if (quality == 0) return;
        _result = quality is { } made ? $"{ItemQuality.Name(made)} work" : "that went wrong, the material is ruined";
        _resultFor = ResultSeconds;
    }

    [Event]
    public void OnDone(Entity<TransformComponent> actor, ref BuildStepDoneEvent ev)
    {
        if (!ev.Undo && !_network.IsConnected && actor.Owner == _clicks.LocalPlayer()) Tell(ev.Quality);
    }

    public override void Update(float deltaTime)
    {
        _resultFor -= deltaTime;
        bool alt = InputActions.IsDown(GameAction.Interact) && !Input.IsGameplayBlockedByUi && !Input.IsMouseCapturedByUi && !_surgery.Busy;
        bool works = alt && InputActions.IsDown(GameAction.AimDownSights);
        if (!works) (_done, _unsent) = (null, 0f);
        if (alt && InputActions.IsPressed(GameAction.TurnPart)) Turn = 1 - Turn;

        string? hint = null;
        if (alt && _clicks.LocalPlayer() is var player && player != Entity.Null && EditorViewport.TryMouseRay(out var origin, out var dir) && Find(player, origin, dir) is { } found)
        {
            float share = works && (_done == null || _done == found.Move && found.Move.Step.Side == BuildSide.Seam) ? Work(player, found, deltaTime) : _building.Begun(player, found.Place, found.Move);
            if (share >= 1f) _done = found.Move;
            hint = Describe(found, share);
        }
        if (_resultFor > 0f) hint = hint == null ? char.ToUpperInvariant(_result[0]) + _result[1..] : $"{hint}   ({_result})";
        ShowHint(hint);
    }

    public readonly record struct Aim(BuildPlace Place, BuildMove Move, Entity Hand, Entity Held);

    /// <summary>What someone would do where the line from the eye points, with what is in their hand.</summary>
    public Aim? Find(Entity player, Vector3D<double> eye, Vector3 dir)
    {
        if (!player.Has<TransformComponent>() || HandReachSystem.Busy(player) || !ActRules.CanAct(player)) return null;
        var hand = HandsSystem.Active(player);
        if (!HandsSystem.Valid(hand)) return null;
        var held = HandsSystem.Held(hand);
        if (held != Entity.Null && held.Has<CleaningToolComponent>()) return null; // the same buttons clean
        if ((Part(player, eye, dir, held) ?? _building.Find(player, held, eye, dir, Far, Turn)) is not { } place) return null;
        return _building.MoveAt(held, place, Turn) is { } move ? new Aim(place, move, hand, held) : null;
    }

    /// <summary>The loose part nearest to the cursor's line that something can be done with.</summary>
    private BuildPlace? Part(Entity player, Vector3D<double> eye, Vector3 dir, Entity held)
    {
        var rules = _building.Rules;
        var from = BuildingSystem.Shoulders(player, rules);
        var near = new List<(float Miss, BuildPlace Place)>();
        Core.World.Query(in Parts, (Entity e, ref TransformComponent t) =>
        {
            Vector3 to = (t.Position - eye).ToFloat();
            float miss = Vector3.Cross(dir, to).Length();
            if (e != held && Vector3.Dot(to, dir) > 0f && miss <= rules.PartRadius && (t.Position - from).Length <= rules.Reach)
                near.Add((miss, new BuildPlace(Entity.Null, default, CardinalSide.Down, e, t.Position)));
        });
        foreach (var (_, place) in near.OrderBy(n => n.Miss))
            if (_building.MoveAt(held, place, Turn) != null) return place;
        return null;
    }

    /// <summary>Works for a while. Returns the share (0..1) that is done.</summary>
    public float Work(Entity player, in Aim aim, float deltaTime)
    {
        _working.Reach(player, aim.Hand, aim.Place.Point, Tool);
        if (!_network.IsConnected) return _building.Work(player, aim.Held, aim.Place, Turn, deltaTime) ?? 0f;
        // The server does it; this only counts along, to know when to stop asking.
        float share = _building.Advance(player, aim.Held, aim.Place, Turn, deltaTime, out _) ?? 0f;
        _unsent += deltaTime;
        if (share < 1f && _unsent < Every) return share;
        Send(aim, _unsent);
        _unsent = 0f;
        return share;
    }

    private void Send(in Aim aim, float seconds)
    {
        var place = aim.Place;
        if (_network.Connection.ServerPeer is not { } server || !Id(aim.Held, out uint held) || !Id(place.Grid, out uint grid) || !Id(place.Item, out uint item)) return;
        Core.NetworkMessageManager.SendMessage(server, new BuildWorkMessage
        {
            Held = held, Grid = grid, Item = item, Cell = place.Cell, Side = (byte)place.Side, Edge = (byte)place.Edge, Turn = (byte)Turn, Point = place.Point, Yaw = place.Yaw, Seconds = seconds
        }, DeliveryMethod.ReliableOrdered);
    }

    /// <summary>0 for nothing. False: the server doesn't know it.</summary>
    private bool Id(Entity e, out uint id)
    {
        id = 0;
        if (e == Entity.Null) return true;
        if (!_registry.TryGetNetId(e, out var net)) return false;
        id = net.Id;
        return true;
    }

    private string Describe(in Aim aim, float share)
    {
        string text = char.ToUpperInvariant(aim.Move.Name[0]) + aim.Move.Name[1..];
        if (aim.Held != Entity.Null && SkeletonHierarchy.IsAlive(aim.Held) && aim.Held.Has<BuildMaterialComponent>())
            text += $"   {aim.Held.Get<BuildMaterialComponent>().Count} in hand, {(Turn == 0 ? "flat" : "upright")}";
        if (aim.Move.Step.Mends > 0f) text += $"   integrity {_building.IntegrityAt(aim.Place) * 100f:F0}%";
        return share > 0f ? $"{text}   {share * 100f:F0}%" : text;
    }

    private void ShowHint(string? text)
    {
        if (text == null)
        {
            if (_hint.IsAlive()) Proto.DespawnWidget(_hint);
            _hint = Entity.Null;
            return;
        }
        if (!_hint.IsAlive()) _hint = Proto.SpawnWidget("BuildHint", layer: 6);
        if (_hint.IsAlive()) _hint.Get<WidgetTextComponent>().Text = text;
    }

    // ------------------------------------------------------------------ items here

    [Event]
    public void OnReachFor(ref BuildReachForEvent ev) => ev.Cancelled |= ev.Item.Has<ItemComponent>() && !_reach.Loose(ev.Item);

    [Event]
    public void OnUsedUp(ref BuildUsedUpEvent ev)
    {
        var used = ev.Item;
        if (ev.Actor != Entity.Null && HandsSystem.All(ev.Actor).Any(h => HandsSystem.Held(h) == used)) _hands.LetGo(ev.Actor, ev.Item);
    }

    [Event]
    public void OnMade(ref BuildMadeEvent ev)
    {
        if (ev.Grid || _network.IsConnected || _bodies.TryLoosen(ev.Made)) return;
        var to = _gravity.Land(ev.Made.Get<TransformComponent>().Position);
        if (!ev.Made.Has<ItemComponent>())
        {
            ref var stands = ref ev.Made.Get<TransformComponent>();
            stands.Position = to.Rest;
            stands.WorldMatrix = stands.LocalMatrix;
            return;
        }
        AddComponent(ev.Made, new FloorItemComponent { Falling = true, To = to, Gravity = 9.81f });
    }

    /// <summary>Alt-clicking a stack with more of the same in hand puts it there.</summary>
    [Event]
    public void OnUse(Entity<BuildMaterialComponent> target, ref ItemInteractionEvent ev)
    {
        if (ev.Handled || target.Owner != ev.Target || !ev.Tool.Has<BuildMaterialComponent>() || !_stock.Loose(ev.Target)) return;
        if (_network.IsConnected) AskToMerge(ref ev);
        else ev.Handled = _stock.Merge(ev.Actor, ev.Tool, ev.Target);
    }

    [Event]
    public void OnUseCoins(Entity<CoinComponent> target, ref ItemInteractionEvent ev)
    {
        if (ev.Handled || target.Owner != ev.Target || !CoinStackSystem.Same(ev.Tool, ev.Target) || !_stock.Loose(ev.Target)) return;
        if (_network.IsConnected) AskToMerge(ref ev);
        else ev.Handled = _coins.Merge(ev.Actor, ev.Tool, ev.Target) > 0;
    }

    private void AskToMerge(ref ItemInteractionEvent ev)
    {
        if (_network.Connection.ServerPeer is not { } server || !Id(ev.Tool, out uint held) || !Id(ev.Target, out uint into)) return;
        Core.NetworkMessageManager.SendMessage(server, new StackMergeMessage { Held = held, Into = into }, DeliveryMethod.ReliableOrdered);
        ev.Handled = true;
    }
}
