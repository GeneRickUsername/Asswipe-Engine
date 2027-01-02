using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Space;
using Asswipe.Shared.Systems.Gravity;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Space;

/// <summary>
/// Knows where every ship is now, and so how to get from the coordinates of one space to those of another. Whoever decides (the
/// server, or a client that plays alone) also flies them: pushes and turns them, lets them fall, and stops them at what is solid.
/// Runs right after <see cref="SpaceSystem"/>.
/// </summary>
public sealed class ShipSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private RailsSystem _rails = default!;

    /// <summary>Ships in ships in ships.</summary>
    internal const int Deepest = 4;
    /// <summary>How far (m) over a hull someone who stands on it can be.</summary>
    private const double Sole = 0.05;
    /// <summary>How much more than <see cref="ShipRulesPrototype.Others"/> ends an orbit, so that it isn't written down again at once.</summary>
    private const double LetsGo = 1.5;
    private const float Degrees = MathF.PI / 180f;

    private readonly record struct Ship(Entity Entity, int Around, ShipMotion Now, ShipHull Hull, SpacePose Pose);

    private static readonly QueryDescription Ships = new QueryDescription().WithAll<ShipComponent, SpaceComponent>();
    private readonly Dictionary<int, Ship> _ships = new();
    private readonly Dictionary<int, float> _reported = new();
    private readonly Dictionary<int, int> _groundedCheckTick = new();
    private readonly List<Entity> _scratch = [];
    private readonly HashSet<int> _parents = [];
    private readonly Dictionary<int, List<SpaceLink>> _links = new();
    private static readonly List<SpaceLink> NoLinks = [];
    private ShipRulesPrototype? _rules;
    private int _tick;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -195;

    public ShipRulesPrototype Rules => _rules ??= Proto.TryIndex<ShipRulesPrototype>(ShipRulesPrototype.DefaultId) ?? new ShipRulesPrototype();

    /// <summary>The spaces that are ships.</summary>
    public IEnumerable<int> Slots => _ships.Keys;

    private double Time => Core.NetworkMessageManager.Clock.Now.TotalSeconds;

    /// <summary>What the drives aboard each ship ask for, along its axes: a push (m/s^2) and a turn (radians a second, each second).</summary>
    public Dictionary<int, (Vector3 Push, Vector3 Turn)> Asked { get; } = new();

    public override void Update(float deltaTime)
    {
        _tick++;
        _scratch.Clear();
        Core.World.Query(in Ships, (Entity e) => _scratch.Add(e));
        if (_scratch.Count == 0 && _ships.Count == 0) return;
        foreach (var e in _scratch)
            if (Decides(e) && !e.Has<CarComponent>() && !Railed(e, deltaTime)) Fly(e, deltaTime);
        Look();
    }

    /// <summary>Whether a formula moves it (<see cref="RailsSystem"/>). Its own engines end that, and so does what a ship runs into.</summary>
    private bool Railed(Entity e, float dt)
    {
        if (!e.Has<RailsComponent>() || e.Get<RailsComponent>().Left) return false;
        var rails = e.Get<RailsComponent>();
        int slot = e.Get<SpaceComponent>().Slot;
        ref var ship = ref e.Get<ShipComponent>();
        if (Asked.GetValueOrDefault(slot) == default && !(rails.Coasts && _rails.OthersShare(rails) > Rules.Others * LetsGo) && !(rails.Coasts && Stopped(slot, ship, ship.Motion with { Fall = FallOf(ship, ship.Motion) }, dt).Held != Vector3.Zero)) return true;
        // It goes on from there as fast as it really flies, even while the sky goes faster.
        if (rails.Orbits && _rails.MotionOf(rails, ship.Around, RailsSystem.SpinOf(e), real: true) is { } motion) ship.Motion = motion;
        e.Get<RailsComponent>().Left = true;
        DirtyReliable<RailsComponent>(e);
        return false;
    }

    public bool Decides(Entity e) => Core.IsServer || !e.Has<ReplicatedTag>();

    /// <summary>Works out where the ships are now.</summary>
    public void Look()
    {
        _ships.Clear();
        double time = Time;
        Core.World.Query(in Ships, (Entity e, ref ShipComponent ship, ref SpaceComponent space) =>
        {
            if (ship.Around == space.Slot) return;
            // Whoever flies it has moved it already. The others go on from what they last heard.
            bool parked = e.Has<CarComponent>() && e.Get<CarComponent>().Sleeping;
            var now = parked || Decides(e) ? ship.Motion : ship.Motion.After(time - ship.Since);
            var pose = new SpacePose(-_spaces.Map.Middle(space.Slot), Quaternion<double>.Identity)
                .Then(new SpacePose(_spaces.Map.Middle(ship.Around) + now.Position, now.Rotation));
            _ships[space.Slot] = new Ship(e, ship.Around, now, ship.Hull, pose);
        });
        _links.Clear();
        _parents.Clear();
        foreach (var parent in _ships.Values) _parents.Add(parent.Around);
        if (_ships.Count == 0) return;
        foreach (int from in _spaces.Map.Open)
            foreach (int to in _spaces.Map.Open)
                if (from != to && Between(from, to, out var pose))
                {
                    if (!_links.TryGetValue(from, out var links)) _links[from] = links = [];
                    links.Add(new SpaceLink(to, pose, _spaces.Map.Middle(to).ToFloat(), _ships.TryGetValue(to, out var ship) && !Inside(from, to) && !_parents.Contains(to) ? ship.Hull : null));
                }
        if (Core.WorldQuery is { } world and not ShipWorldQuery) Core.WorldQuery = new ShipWorldQuery(world, this);
    }

    /// <summary>The spaces that can be seen and touched from a point, besides its own. Only read while the ships stand still, so any thread may ask.</summary>
    public IReadOnlyList<SpaceLink> LinksAt(in Vector3D<double> point) => _links.Count > 0 && _links.TryGetValue(_spaces.SlotAt(point), out var links) ? links : NoLinks;

    // ------------------------------------------------------------------ from one space to another

    /// <summary>The way from one space to another: into the ships round it, and out of the ships it is in. False when they have nothing to do with each other.</summary>
    public bool Between(int from, int to, out SpacePose pose)
    {
        pose = SpacePose.Same;
        if (from == to) return true;
        if (_ships.Count == 0) return false;
        // Out of the one until the other is somewhere on the way out too.
        var outward = SpacePose.Same;
        for (int at = from, depth = 0; depth <= Deepest; depth++)
        {
            var inward = SpacePose.Same;
            for (int other = to, deep = 0; deep <= Deepest; deep++)
            {
                if (other == at) { pose = outward.Then(inward.Back); return true; }
                if (!_ships.TryGetValue(other, out var in_)) break;
                inward = inward.Then(in_.Pose);
                other = in_.Around;
            }
            if (!_ships.TryGetValue(at, out var ship)) return false;
            outward = outward.Then(ship.Pose);
            at = ship.Around;
        }
        return false;
    }

    /// <summary>Whether a space is a ship in another one, or in a ship in it.</summary>
    public bool Inside(int slot, int other)
    {
        for (int i = 0; i <= Deepest && _ships.TryGetValue(slot, out var ship); i++)
            if ((slot = ship.Around) == other) return true;
        return false;
    }

    /// <summary>The space a ship flies in, or -1.</summary>
    // Distances must be compared in the surrounding space, never between lattice origins.
    public const double SimulationRange = 64;
    public double DistanceSquared(int here, in Vector3D<double> at, int slot, in ShipComponent ship)
    {
        if (here == slot || Inside(here, slot)) return -1;
        if (here != ship.Around && !Inside(here, ship.Around)) return double.PositiveInfinity;
        if (!Between(here, ship.Around, out var pose)) return double.PositiveInfinity;
        return (pose.Of(at) - _spaces.Map.Middle(ship.Around) - ship.Position).LengthSquared;
    }

    /// <summary>The space it flies in, or -1.</summary>
    public int Around(int slot) => _ships.TryGetValue(slot, out var ship) ? ship.Around : -1;

    public ShipMotion? MotionOf(int slot) => _ships.TryGetValue(slot, out var ship) ? ship.Now : null;

    public bool SupportsPuddles(in Vector3D<double> point) => HullOf(_spaces.SlotAt(point)) != null;

    public ShipHull? HullOf(int slot) => _ships.TryGetValue(slot, out var ship) ? ship.Hull : null;

    /// <summary>How fast a point of a ship's space moves in the space around it, in the axes of that.</summary>
    public Vector3 VelocityAt(int slot, in Vector3D<double> point) =>
        _ships.TryGetValue(slot, out var ship) ? ship.Now.VelocityAt(point - _spaces.Map.Middle(slot)).ToFloat() : Vector3.Zero;

    /// <summary>The ship someone is aboard, or just went off: the smallest one whose box holds their middle or their feet, so that one can stand on a roof too.
    /// Their own space when they stay in it.</summary>
    public int Aboard(in Vector3D<double> feet, in Vector3D<double> point)
    {
        int here = _spaces.SlotAt(point), best = here;
        float smallest = float.PositiveInfinity;
        foreach (var (slot, ship) in _ships)
        {
            if (ship.Around != here || ship.Hull.Volume >= smallest) continue;
            var (back, middle) = (ship.Pose.Back, _spaces.Map.Middle(slot));
            if (ship.Hull.Holds(back.Of(point) - middle) || ship.Hull.Holds(back.Of(feet) - middle, Sole)) (best, smallest) = (slot, ship.Hull.Volume);
        }
        if (best != here || !_ships.TryGetValue(here, out var own)) return best;
        // Too far out for the space around it, they stay with the ship.
        return own.Hull.Holds(point - _spaces.Map.Middle(here), Rules.Leave) || own.Hull.Holds(feet - _spaces.Map.Middle(here), Rules.Leave) || _spaces.SlotAt(own.Pose.Of(point)) != own.Around ? here : own.Around;
    }

    /// <summary>The same place in the space of <paramref name="reference"/>: someone may have boarded for one of client and server, and not yet for the other.</summary>
    public Vector3D<double> SameSide(in Vector3D<double> point, in Vector3D<double> reference) =>
        _ships.Count > 0 && Between(_spaces.SlotAt(point), _spaces.SlotAt(reference), out var pose) ? pose.Of(point) : point;

    // ------------------------------------------------------------------ flying

    /// <summary>Puts a ship somewhere, in the space it flies in.</summary>
    public void Set(int slot, in ShipMotion motion)
    {
        var e = _spaces.EntityOf(slot);
        if (e == Entity.Null || !e.Has<ShipComponent>()) return;
        Write(e, motion, reliable: true);
        Look();
    }

    /// <summary>Lets a ship fly on in another space, or from another motion. Look afterwards.</summary>
    public void Carry(Entity e, int around, in ShipMotion motion)
    {
        e.Get<ShipComponent>().Around = around;
        Write(e, motion, reliable: true);
    }

    /// <summary>Moves it here, without telling anyone.</summary>
    public void Keep(Entity e, in ShipMotion motion)
    {
        ref var ship = ref e.Get<ShipComponent>();
        ship.Motion = motion;
        ship.Since = Time;
    }

    /// <summary>Moves it, and tells everyone.</summary>
    public void Write(Entity e, in ShipMotion motion, bool reliable)
    {
        Keep(e, motion);
        if (reliable) DirtyReliable<ShipComponent>(e); else Dirty<ShipComponent>(e);
    }

    private void Fly(Entity e, float dt)
    {
        var ship = e.Get<ShipComponent>();
        int slot = e.Get<SpaceComponent>().Slot;
        var (push, turn) = Asked.GetValueOrDefault(slot);
        var now = _rails.Fly(ship.Around, ship.Motion, dt);

        Vector3 turning = turn != Vector3.Zero ? Limit(now.Turning + turn * dt, Rules.MostTurning * Degrees) : Slowed(now.Turning, Rules.Steady * Degrees * dt);
        var velocity = now.Velocity;
        // Far out the ground turning along would be most of it, so that doesn't count.
        var along = _rails.TurnsAlong(ship.Around, now.Position);
        double speed = (velocity + along).Length;
        // At full speed the engines only bring it round.
        if (speed > Rules.MostSpeed) velocity = (velocity + along) * (Rules.MostSpeed / speed) - along;
        if (speed >= Rules.MostSpeed && Vector3D.Dot(Vector3D.Transform(push.ToDouble(), now.Rotation), velocity + along) > 0) push = Vector3.Zero;
        var next = now with { Turning = turning, Push = push, Velocity = velocity, Fall = e.Has<MooredComponent>() ? Vector3.Zero : FallOf(ship, now), Held = default };
        // A station that spins keeps spinning, whatever is near it. One that isn't in orbit is held up where it is.
        if (e.Has<SpinComponent>()) next = next with
        {
            Turning = e.Get<SpinComponent>().TurnsPerMinute * TurningFrame.TurnPerMinute, Fall = Vector3.Zero,
            Held = Vector3.Transform(-next.Fall, new SpacePose(default, now.Rotation).Back.TurnFloat)
        };
        else if (ship.Held != Vector3.Zero && push == Vector3.Zero && turn == Vector3.Zero
              && now.Velocity.LengthSquared < 1e-6 && now.Turning == Vector3.Zero
              && _groundedCheckTick.TryGetValue(slot, out int lastChk) && _tick - lastChk < 15)
        {
            // Parked/landed ship resting on ground with zero thrust/turn: skip 16-48 hull terrain raycasts on intermediate frames!
            next = now with { Push = Vector3.Zero, Turning = Vector3.Zero, Fall = Vector3.Zero, Held = ship.Held };
        }
        else
        {
            next = Stopped(slot, ship, next, dt);
            if (next.Held != Vector3.Zero && next.Velocity.LengthSquared < 1e-6 && next.Turning == Vector3.Zero)
                _groundedCheckTick[slot] = _tick;
        }

        bool slides = next.Held != Vector3.Zero && ship.Held != Vector3.Zero;
        // The moment something begins or ends has to arrive. In between, the next report is as good as the last.
        bool changed = (next.Push == Vector3.Zero) != (ship.Push == Vector3.Zero) || (next.Turning == Vector3.Zero) != (ship.Turning == Vector3.Zero)
            || (next.Fall == Vector3.Zero) != (ship.Fall == Vector3.Zero) || (next.Held == Vector3.Zero) != (ship.Held == Vector3.Zero)
            || !slides && (next.Velocity - now.Velocity).Length > 1e-3;
        bool curves = next.Turning != ship.Turning || next.Push != ship.Push || next.Fall != ship.Fall || next.Held != ship.Held || slides && next.Velocity != ship.Velocity || next.Push != Vector3.Zero && next.Turning != Vector3.Zero;
        float waited = _reported.GetValueOrDefault(slot) + dt;
        // Their clocks run a little differently.
        bool moves = next.Turning != Vector3.Zero || next.Velocity != default;
        bool due = changed || curves && waited >= Rules.Report || moves && waited >= Rules.Remind;
        _reported[slot] = due ? 0f : waited;
        if (due) Write(e, next, changed);
        else Keep(e, next);
    }

    /// <summary>What gravity does to a ship (m/s^2), in the space around it: that of the world there, and of every other body.</summary>
    private Vector3 FallOf(in ShipComponent ship, in ShipMotion now)
    {
        var middle = _spaces.Map.Middle(ship.Around) + new SpacePose(now.Position, now.Rotation).Of(ship.HullCenter.ToDouble());
        return _gravity.Field.On(ship.Around, middle) * TurningFrame.Gravity
            + (_rails.SkyOver(ship.Around) is { } sky ? (sky.PullAt(middle) + sky.AsideAt(middle, now.Velocity)).ToFloat() : Vector3.Zero);
    }

    private static Vector3 Limit(Vector3 v, float most) => v.Length() is var length && length > most ? v * (most / length) : v;
    private static Vector3 Slowed(Vector3 v, float by) => v.Length() is var length && length <= by ? Vector3.Zero : v * (1f - by / length);

    /// <summary>Takes away the part of the movement that would bring the hull into something solid of the space around it, and says what that holds it with.</summary>
    private ShipMotion Stopped(int slot, in ShipComponent ship, ShipMotion motion, float dt)
    {
        if (Core.WorldQuery is not ShipWorldQuery world) return motion;
        var pull = Vector3D.Transform(motion.Push.ToDouble(), motion.Rotation) + motion.Fall.ToDouble();
        var contact = new HullContact(motion.Velocity + pull * dt, pull);
        if (contact.Velocity.Length < 1e-6 && motion.Turning == Vector3.Zero) return motion;
        var turned = new SpacePose(_spaces.Map.Middle(ship.Around) + motion.Position, motion.Rotation);
        var back = turned.Back.TurnFloat;
        Vector3 own = Vector3.Transform(contact.Velocity.ToFloat(), back);
        // What turns swings its corners about, so then every side looks.
        IEnumerable<Vector3> points = motion.Turning == Vector3.Zero ? ship.Hull.Facing(own, Rules.LookPoints) : ship.Hull.Facing(Vector3.One, Rules.LookPoints).Concat(ship.Hull.Facing(-Vector3.One, Rules.LookPoints));
        foreach (var point in points)
        {
            var moves = (motion with { Velocity = contact.Velocity }).VelocityAt(point.ToDouble()).ToFloat();
            float speed = moves.Length();
            if (speed < 1e-4f) continue;
            if (world.RaycastFor(slot, turned.Of(point.ToDouble()), moves / speed, speed * dt + Rules.Clearance, out var wall)) contact.Against(wall.Normal.ToDouble());
        }
        // What slides along the ground hardly moves toward it, so it also looks straight down.
        if (motion.Fall.Length() is > 1e-4f and var falls)
        {
            Vector3 down = motion.Fall / falls;
            float sinks = MathF.Max(0f, Vector3.Dot(contact.Velocity.ToFloat(), down));
            foreach (var point in ship.Hull.Facing(Vector3.Transform(down, back), Rules.LookPoints))
                if (world.RaycastFor(slot, turned.Of(point.ToDouble()), down, sinks * dt + Rules.Clearance, out var ground)) contact.Against(ground.Normal.ToDouble());
        }
        if (!contact.Hit) return motion;
        contact.Rub(Rules.Grip, dt);
        Vector3 held = Vector3.Transform((contact.Pull - motion.Fall.ToDouble()).ToFloat(), back);
        return motion with { Velocity = contact.Velocity, Push = Vector3.Zero, Turning = Vector3.Zero, Fall = Vector3.Zero, Held = held };
    }
}
