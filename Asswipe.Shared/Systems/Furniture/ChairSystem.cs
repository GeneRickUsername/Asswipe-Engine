using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Space;
using Asswipe.Shared.Furniture;
using Asswipe.Shared.Systems.Cars;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Systems.Furniture;

/// <summary>
/// Who may sit in a chair, and sitting them down and getting them up. <see cref="SitMovementSystem"/> moves them. Online only
/// the server calls these; everyone else sees the components come and go.
/// </summary>
public sealed class ChairSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -71; // before movement

    /// <summary>How far (m) over the seat the line from a body to it ends, clear of the chair itself.</summary>
    private const float OverSeat = 0.3f;
    /// <summary>A loose chair can be sat in when its up and that of the place have at least this in common.</summary>
    private const float Upright = 0.7f;

    private static readonly QueryDescription Sitters = new QueryDescription().WithAll<SeatedComponent>();
    private readonly List<Entity> _scratch = new();
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private SpaceSystem _spaces = default!;

    /// <summary>Who sits in a chair, or <see cref="Entity.Null"/>.</summary>
    public Entity Sitter(Entity chair)
    {
        var found = Entity.Null;
        Core.World.Query(in Sitters, (Entity e, ref SeatedComponent s) => { if (s.Chair == chair) found = e; });
        return found;
    }

    /// <summary>Why a body could not sit in a chair even if it stood at it (null = it could).</summary>
    public string? Refusal(Entity body, Entity chair)
    {
        if (!Chairs.IsChair(chair)) return "not a chair";
        if (Toppled(chair)) return "tipped over";
        if (!body.IsAlive() || !body.Has<CombatMovementComponent>() || !body.Has<TransformComponent>() || LimpOrDead(body) || !ActRules.CanAct(body)) return "can't act";
        if (body.Has<SeatedComponent>()) return "already sitting";
        if (body.Has<MachineOperatorComponent>()) return "busy at a machine";
        return Sitter(chair) is var who && who != Entity.Null && who != body ? "taken" : null;
    }

    /// <summary>Why a body can't sit in a chair now (null = it can).</summary>
    /// <param name="slack">How much farther (m) it may be, for a server that sees it a moment late.</param>
    public string? WhyNot(Entity body, Entity chair, float slack = 0f)
    {
        if (Refusal(body, chair) is { } refusal) return refusal;
        var t = chair.Get<TransformComponent>();
        var c = chair.Get<ChairComponent>();
        var middle = body.Get<TransformComponent>().Position + (CombatMovementSystem.UpOf(body) * _gravity.Rules.CenterHeight).ToDouble();
        if ((Chairs.Seat(t, c) - middle).Length > c.Reach + slack) return "too far";
        Vector3 way = (Chairs.Seat(t, c with { Seat = c.Seat + Vector3.UnitY * OverSeat }) - middle).ToFloat();
        return way.Length() > 0.01f && Core.WorldQuery.RaycastWorld(middle, Vector3.Normalize(way), way.Length(), out _) ? "something is in the way" : null;
    }

    /// <summary>Sits a body down. Gives back why not, or null when it does.</summary>
    public string? Sit(Entity body, Entity chair, float slack = 0f)
    {
        if (WhyNot(body, chair, slack) is { } reason) return reason;
        AddComponent(body, new SeatedComponent { Chair = chair });
        AddComponent(body, new HeldInPlaceComponent());
        return null;
    }

    /// <summary>It came off what it was bolted to, and lies on its side or still tumbles.</summary>
    private bool Toppled(Entity chair)
    {
        if (!CarFixtureSystem.TornOff(chair)) return false;
        var t = chair.Get<TransformComponent>();
        return chair.Has<TumblingComponent>() || Vector3.Dot(Vector3.Transform(Vector3.UnitY, t.Rotation), _gravity.UpAt(t.Position)) < Upright;
    }

    public void GetUp(Entity body)
    {
        if (!body.IsAlive() || !body.Has<SeatedComponent>()) return;
        var chair = body.Get<SeatedComponent>().Chair;
        RemoveComponent<SeatedComponent>(body);
        RemoveComponent<HeldInPlaceComponent>(body);
        // A loose one may have lain on whoever sat in it.
        if (Chairs.IsChair(chair) && CarFixtureSystem.TornOff(chair) && !chair.Has<TumblingComponent>()) AddComponent(chair, new TumblingComponent { From = TumblingComponent.Nowhere });
    }

    /// <summary>A chair that goes through a wormhole takes along who sits in it.</summary>
    [Event]
    public void OnCrossed(Entity<ChairComponent> chair, ref SpaceCrossedEvent ev)
    {
        var body = Sitter(chair.Owner);
        if (body == Entity.Null || !body.Has<TransformComponent>()) return;
        var offset = (body.Get<TransformComponent>().Position - ev.From).ToFloat();
        _spaces.Cross(body, ev.To + Vector3.Transform(offset, ev.Turn).ToDouble(), ev.Turn);
    }

    /// <summary>Such a body can't sit down, and falls out of a chair that has no belt.</summary>
    public static bool LimpOrDead(Entity body) =>
        body.Has<DeadComponent>() || body.Has<RagdollComponent>() && body.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp ||
        body.Has<HitReactionComponent>() && body.Get<HitReactionComponent>() is var hit && (hit.KnockedDown || hit.Dead || hit.Dying);

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Sitters, (Entity e, ref SeatedComponent s) =>
        {
            if ((Core.IsServer || !e.Has<NetworkIdComponent>()) && (!Chairs.IsChair(s.Chair) || LimpOrDead(e) && !Chairs.Buckled(e))) _scratch.Add(e);
        });
        foreach (var e in _scratch) GetUp(e);
    }
}
