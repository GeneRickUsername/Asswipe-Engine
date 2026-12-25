using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// Slides loose chairs and machines around: whoever has hold of one pulls it to where they point, over whatever it stands on. It moves as
/// one stiff body (<see cref="TumbleSystem"/>), so it catches on what is in the way and falls off edges.
/// </summary>
public sealed class DragSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private CarTankSystem _tanks = default!;
    [Dependency] private MendSystem _mending = default!;

    private static readonly QueryDescription Dragged = new QueryDescription().WithAll<DraggedComponent>();
    private readonly List<Entity> _scratch = [];

    /// <summary>Who says nothing for this long (s) has let go.</summary>
    private const float Patience = 0.5f;
    /// <summary>It is pulled this far up its side, so that it slides rather than tips over.</summary>
    private const float Low = 0.15f;

    /// <summary>How upright (the upward part of its up) something has to be to be kept that way, and how fast (1/s) that is.</summary>
    private const float Steady = 0.6f, Settles = 5f;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -196; // before TumbleSystem

    /// <summary>What keeps someone from taking hold of something there, or null.</summary>
    public string? Refusal(Entity actor, Entity thing, Vector3 grab)
    {
        if (!CarFixtureSystem.Stands(thing)) return "nothing to slide";
        if (!CarFixtureSystem.Loose(thing)) return "it is bolted down";
        if (!SkeletonHierarchy.IsAlive(actor) || !actor.Has<TransformComponent>() || !ActRules.CanAct(actor)) return "can't act";
        if (thing.Has<DraggedComponent>() && thing.Get<DraggedComponent>().By != actor) return "someone else has it";
        var t = thing.Get<TransformComponent>();
        // Written so that numbers that aren't numbers fail too.
        return ItemPlacements.TorsoDistance(actor, t.Position + Vector3.Transform(grab, t.Rotation).ToDouble()) <= ItemPlacements.ReachOf(actor) ? null : "too far";
    }

    /// <summary>Takes hold of something, or goes on sliding it.</summary>
    /// <param name="to">Where the point they hold should go, from their feet.</param>
    /// <returns>Why not, or null.</returns>
    public string? Drag(Entity actor, Entity thing, Vector3 grab, Vector3 to)
    {
        if (!float.IsFinite(to.LengthSquared())) return "nowhere";
        // Whoever has just gone through a door of a ship is nowhere near it for a moment.
        bool coming = SkeletonHierarchy.IsAlive(thing) && thing.Has<DraggedComponent>() && thing.Get<DraggedComponent>().By == actor && Follows(thing, actor);
        if (!coming && Refusal(actor, thing, grab) is { } reason)
        {
            Release(actor);
            return reason;
        }
        if (!thing.Has<DraggedComponent>())
        {
            Release(actor);
            AddComponent(thing, new DraggedComponent());
            _mending.Forget(thing);
        }
        float reach = (float)ItemPlacements.ReachOf(actor);
        thing.Get<DraggedComponent>() = new DraggedComponent { By = actor, Grab = grab, To = to.Length() > reach ? to * (reach / to.Length()) : to };
        if (!thing.Has<TumblingComponent>()) AddComponent(thing, new TumblingComponent { From = TumblingComponent.Nowhere });
        return null;
    }

    public void Release(Entity actor)
    {
        _scratch.Clear();
        Core.World.Query(in Dragged, (Entity e, ref DraggedComponent d) => { if (d.By == actor) _scratch.Add(e); });
        foreach (var e in _scratch) RemoveComponent<DraggedComponent>(e);
    }

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Dragged, (Entity e, ref DraggedComponent d) =>
        {
            d.Silent += deltaTime;
            if (d.Silent > Patience || !CarFixtureSystem.Loose(e) || Refusal(d.By, e, d.Grab) != null && !Follows(e, d.By)) _scratch.Add(e);
        });
        foreach (var e in _scratch) RemoveComponent<DraggedComponent>(e);
        _scratch.Clear();
        Core.World.Query(in Dragged, (Entity e, ref DraggedComponent d) => { if (Follows(e, d.By)) _scratch.Add(e); });
        foreach (var e in _scratch)
        {
            // Whoever pulls it has gone aboard something, or left it.
            if (!_ships.Between(_spaces.SlotOf(e), _spaces.SlotOf(e.Get<DraggedComponent>().By), out var pose)) continue;
            _spaces.Cross(e, pose.Of(e.Get<TransformComponent>().Position), pose.TurnFloat);
            e.Get<TumblingComponent>().Velocity = Vector3.Zero;
            DirtyReliable<TransformComponent>(e);
        }
    }

    private bool Follows(Entity thing, Entity by) => SkeletonHierarchy.IsAlive(by) && by.Has<TransformComponent>() && ActRules.CanAct(by) &&
        _spaces.SlotOf(thing) is var from && _spaces.SlotOf(by) is var to && from != to && _ships.Between(from, to, out _);

    /// <summary>Pulls at something for a tick, if anyone does.</summary>
    internal bool Pull(Entity thing, CarLayout lump, ref TumblingComponent moves, float dt)
    {
        if (!thing.Has<DraggedComponent>()) return false;
        var drag = thing.Get<DraggedComponent>();
        var rules = _tanks.Rules;
        var t = thing.Get<TransformComponent>();
        var feet = drag.By.Get<TransformComponent>().Position;
        bool falls = _gravity.At(t.Position).Length() >= _gravity.Rules.Weightless;
        Vector3 up = falls ? _gravity.UpAt(t.Position) : CombatMovementSystem.UpOf(drag.By);
        Vector3 arm = Vector3.Transform(lump.Center, t.Rotation), spin = Vector3.Transform(moves.Turning, t.Rotation), speed = moves.Velocity + Vector3.Cross(spin, arm);
        Vector3 held = Vector3.Transform(drag.Grab, t.Rotation), from = held - arm;
        Vector3 wants = (feet - t.Position).ToFloat() + drag.To - held;
        if (falls)
        {
            // Along the floor, and from low down.
            wants = Upright.Level(wants, up);
            from = Upright.Level(from, up);
            var size = lump.Max - lump.Min;
            float half = MathF.Abs(Vector3.Dot(Vector3.Transform(Vector3.UnitX, t.Rotation), up)) * size.X / 2f + MathF.Abs(Vector3.Dot(Vector3.Transform(Vector3.UnitY, t.Rotation), up)) * size.Y / 2f +
                MathF.Abs(Vector3.Dot(Vector3.Transform(Vector3.UnitZ, t.Rotation), up)) * size.Z / 2f;
            from -= up * (half * (1f - 2f * Low));
        }
        wants *= rules.DragFollows;
        // Not into whoever pulls it: from there it backs off.
        Vector3 away = Upright.Level((t.Position - feet).ToFloat() + arm, up);
        if (away.Length() is > 0.01f and var apart)
        {
            away /= apart;
            Vector3 box = lump.Max - lump.Min, toward = Vector3.Transform(away, Quaternion.Conjugate(t.Rotation));
            float clear = MathF.Min(MathF.Min(box.X / MathF.Max(2f * MathF.Abs(toward.X), 1e-3f), box.Y / MathF.Max(2f * MathF.Abs(toward.Y), 1e-3f)), box.Z / MathF.Max(2f * MathF.Abs(toward.Z), 1e-3f)) + rules.DragClear;
            float least = (clear - apart) * rules.DragFollows, goes = Vector3.Dot(wants, away);
            if (goes < least) wants += away * (least - goes);
        }
        if (wants.Length() > rules.DragSpeed) wants *= rules.DragSpeed / wants.Length();
        Vector3 lacks = wants - (speed + Vector3.Cross(spin, from));
        if (falls) lacks = Upright.Level(lacks, up);
        if (lacks.Length() is > 1e-4f and var much)
        {
            Vector3 way = lacks / much;
            CarBody.Push(lump, ref speed, ref spin, t.Rotation, from, way * MathF.Min(much * CarBody.Heavy(lump, t.Rotation, from, way), rules.DragForce * dt));
        }
        // Hands keep what stands from tipping over, but don't set up what lies.
        if (falls && Vector3.Transform(Vector3.UnitY, t.Rotation) is var top && Vector3.Dot(top, up) > Steady)
            spin = up * Vector3.Dot(spin, up) * MathF.Max(0f, 1f - Settles * dt) + Vector3.Cross(top, up) * Settles;
        moves.Velocity = speed - Vector3.Cross(spin, arm);
        moves.Turning = Vector3.Transform(spin, Quaternion.Conjugate(t.Rotation));
        return true;
    }
}
