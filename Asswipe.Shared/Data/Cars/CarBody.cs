using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Prototypes.Cars;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Cars;

/// <summary>
/// Moves a car as one stiff body: it falls, its wheels push it off the ground through their springs and grip it, and its corners
/// stop at what they hit. What is solid is looked up once a tick with a ray for each wheel and corner, and is a plane from then on.
/// </summary>
public sealed class CarBody(CarLayout car, CarRulesPrototype rules)
{
    /// <summary>Integrate one chassis substep and return whether the hull touched a surface.</summary>
    public delegate bool Contacts(float dt, ref Vector3 at, ref Quaternion<double> turn, ref Vector3 speed, ref Vector3 spin);

    /// <summary>What is solid along a line.</summary>
    /// <param name="from">From the middle of the car's space, in the axes of the space it drives in.</param>
    public delegate bool Look(Vector3 from, Vector3 direction, float most, out float distance, out Vector3 normal);

    /// <summary>How high (m) a point is over water, and the way up there. False where there is none.</summary>
    public delegate bool Water(Vector3 from, out float over, out Vector3 up);

    // A borrowed collider can stop this chassis, but its owner must receive the reaction.
    public readonly record struct Reaction(int Slot, Vector3 Point, Vector3 Impulse, SpacePose? Crossing);
    public List<Reaction> Reactions { get; } = [];
    internal (int Slot, SpacePose? Crossing) ProbeOwner;
    private readonly record struct Plane(Vector3 Point, Vector3 Normal, int Slot = 0, SpacePose? Crossing = null);

    /// <summary>A wheel looks from this far (m) over its block's middle, so that a kerb it is already on still counts.</summary>
    private const float Over = 0.4f;
    /// <summary>A corner looks from this far (m) inside the car.</summary>
    private const float Inside = 0.4f;
    /// <summary>How fast (m/s) it is pushed out of what it is in, at most, and how deep (m) it may stay in.</summary>
    private const float PushesOut = 2f, Deep = 0.01f;
    /// <summary>The ground has to face a wheel at least this much to carry it.</summary>
    private const float Faces = 0.3f;

    private readonly List<Plane> _solid = [];
    private readonly List<(Vector3 At, Plane On, CarFixture? Of, int Corner)> _touching = [];
    private readonly Plane?[] _under = new Plane?[car.Wheels.Count];

    /// <summary>What each of its blocks was pushed with by what it hit (Ns, in the space around it) in the last step.</summary>
    public Dictionary<SpillCell, Vector3> Struck { get; } = new();

    /// <summary>What is bolted onto it and can hit something too.</summary>
    public IReadOnlyList<CarFixture> Fixtures { get; set; } = [];

    /// <summary>Its treads, legs and hover pads.</summary>
    public CarGear Gear { get; } = new(car, rules);

    /// <summary>Driven wheels and treads that touched the ground last time.</summary>
    public int Pulling { get; private set; }
    /// <summary>How much its wheels slid in the last step, because they were asked for more than their grip: braking, spinning or going sideways. 0: they all rolled. 1: they were asked for twice their grip.</summary>
    public float Slides { get; private set; }
    /// <summary>Anything touched.</summary>
    public bool Touches { get; private set; }
    public bool HullContact { get; private set; }

    /// <summary>How far (degrees) the front wheels are turned.</summary>
    public static float SteerAngle(CarRulesPrototype rules, float steer, float speed) =>
        Math.Clamp(steer, -1f, 1f) * float.Lerp(rules.SteerSlow, rules.SteerFast, Math.Clamp(MathF.Abs(speed) / rules.Fast, 0f, 1f));

    /// <summary>How fast the car goes the way it drives (m/s).</summary>
    public static float SpeedOf(in ShipMotion motion, CardinalSide forward) =>
        (float)Vector3D.Dot(motion.Velocity, Vector3D.Transform(forward.Normal().ToDouble(), motion.Rotation));

    /// <param name="origin">Where the middle of the car's space is in its grid.</param>
    /// <param name="fall">What gravity does (m/s^2), in the space around it.</param>
    /// <param name="torque">Nm on all driven wheels and treads together.</param>
    /// <param name="brake">0..1.</param>
    /// <param name="gas">What legs and pads get of it: -1 full backwards to 1 full ahead.</param>
    /// <param name="powered">An engine runs.</param>
    /// <returns>The motion afterwards. Its push is all that isn't gravity, over this step.</returns>
    public ShipMotion Step(in ShipMotion now, Vector3 origin, Vector3 fall, float steer, float torque, float brake, float dt, Look look, float gas = 0f, bool powered = false, Water? water = null, Contacts? contacts = null, bool supportOnly = false)
    {
        var turn = now.Rotation;
        var q = Turn(turn);
        Vector3 center = car.Center - origin, arm = Vector3.Transform(center, q);
        Vector3 spin = Vector3.Transform(now.Turning, q), speed = now.Velocity.ToFloat() + Vector3.Cross(spin, arm), at = arm;
        LookAround(q, origin, speed, spin, arm, fall, dt, look, contacts == null && !supportOnly);
        var asks = new CarAsks(steer, gas, brake, powered);
        Gear.Look(q, origin, speed, fall, asks, dt, look, water);

        float angle = SteerAngle(rules, steer, SpeedOf(now, car.Forward)) * MathF.PI / 180f;
        float h = dt / rules.Steps, weight = car.Mass * fall.Length();
        HullContact = _touching.Count > 0;
        (Pulling, Touches) = (0, HullContact);
        Struck.Clear();
        Reactions.Clear();
        var (together, each) = (Vector3.Zero, 0f);
        var (stood, slid) = (0f, 0f);
        for (int step = 0; step < rules.Steps; step++)
        {
            q = Turn(turn);
            speed += fall * h;
            speed -= speed * MathF.Min(1f, speed.Length() * rules.Drag / car.Mass * h);
            for (int i = 0; i < car.Wheels.Count; i++)
                if (_under[i] is { } ground) Roll(car.Wheels[i], ground, step == 0);
            Gear.Push(ref speed, ref spin, at, q, fall, asks, torque, h, step == 0);
            for (int again = 0; again < 3; again++)
                foreach (var (at_, solid, fixture, index) in _touching) Stop(at_, solid, fixture, index);

            if (spin.Length() is var rate && rate > rules.MostTurning) spin *= rules.MostTurning / rate;
            if (contacts != null)
            {
                HullContact |= contacts(h, ref at, ref turn, ref speed, ref spin);
                continue;
            }
            at += speed * h;
            if (spin.Length() is > 1e-7f and var turns)
                turn = Quaternion<double>.Normalize(Quaternion<double>.CreateFromAxisAngle((spin / turns).ToDouble(), turns * h) * turn);
        }

        Share(together, each);
        Slides = stood > 0f ? slid / stood : 0f;
        Pulling += Gear.Pulling;
        Touches |= Gear.Touches || HullContact;
        q = Turn(turn);
        arm = Vector3.Transform(center, q);
        var velocity = (speed - Vector3.Cross(spin, arm)).ToDouble();
        var back = Quaternion.Conjugate(q);
        Vector3 push = ((velocity - now.Velocity).ToFloat() / dt) - fall;
        return new ShipMotion(now.Position + (at - arm).ToDouble(), turn, velocity, Vector3.Transform(spin, back), Vector3.Transform(push, back), fall);

        void Push(Vector3 from, Vector3 impulse) => CarBody.Push(car, ref speed, ref spin, q, from, impulse);
        float Heavy(Vector3 from, Vector3 way) => CarBody.Heavy(car, q, from, way);

        void Roll(in CarLayout.Wheel wheel, in Plane ground, bool first)
        {
            Vector3 up = Vector3.Transform(Vector3.UnitY, q), normal = ground.Normal;
            float faces = Vector3.Dot(up, normal);
            if (faces < Faces) return;
            var (drop, travel, bounce, damping) = wheel.Sprung ? (rules.SprungDrop, rules.SprungTravel, rules.SprungBounce, rules.SprungDamping)
                : (rules.RigidDrop, rules.RigidTravel, rules.RigidBounce, rules.RigidDamping);
            Vector3 mount = at + Vector3.Transform(wheel.At - car.Center, q) + up * Over;
            float far = Vector3.Dot(mount - ground.Point, normal) / faces, pressed = Over + drop + rules.WheelRadius - far;
            if (pressed <= 0f) return;
            Touches = true;
            Vector3 from = mount - up * far - at, moves = speed + Vector3.Cross(spin, from);
            float carries = car.Mass / car.Wheels.Count, swing = MathF.Tau * bounce;
            float force = carries * (swing * swing * (pressed + MathF.Max(0f, pressed - travel) * rules.StopStiffness) - 2f * damping * swing * Vector3.Dot(moves, normal));
            float press = Math.Clamp(force * h, 0f, car.Mass * 4f * MathF.Max(fall.Length(), 1f) * h);
            if (press <= 0f) return;
            Push(from, normal * press);

            Vector3 ahead = car.Forward.Normal();
            if (wheel.Steers) ahead = Vector3.Transform(ahead, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -angle));
            // A wheel that sits askew rolls the way it is set.
            else if (MathF.Abs(Vector3.Dot(wheel.Axis, ahead)) > 0.5f) ahead = Vector3.Cross(Vector3.UnitY, wheel.Axis);
            ahead = Vector3.Transform(ahead, q);
            ahead = Vector3.Normalize(ahead - normal * Vector3.Dot(ahead, normal));
            Vector3 aside = Vector3.Cross(normal, ahead);
            moves = speed + Vector3.Cross(spin, from);
            float along = 0f;
            if (wheel.Driven)
            {
                if (first) Pulling++;
                along = torque / Math.Max(1, car.DrivenWheels + car.DrivenTreads) / rules.WheelRadius * h;
            }
            float slows = (brake * rules.Brake + rules.Rolling) * weight / car.Wheels.Count * h;
            along += Math.Clamp(-Vector3.Dot(moves, ahead) * Heavy(from, ahead) - along, -slows, slows);
            Vector3 grips = ahead * along - aside * (Vector3.Dot(moves, aside) * Heavy(from, aside));
            float most = rules.Grip * press;
            stood += press;
            if (grips.Length() is var pulls && pulls > most)
            {
                grips *= most / pulls;
                slid += press * MathF.Min(1f, pulls / most - 1f);
            }
            Push(from, grips);
        }

        void Stop(Vector3 corner, in Plane solid, CarFixture? fixture, int index)
        {
            var before = speed;
            Hold(corner, solid);
            var push = (speed - before) * car.Mass;
            if (push == Vector3.Zero) return;
            if (solid.Slot > 0) Reactions.Add(new(solid.Slot, solid.Point, -push, solid.Crossing));
            together += push;
            each += push.Length();
            // What the bolts pass on to the car.
            if (fixture != null) fixture.Pushed += Vector3.Transform(push, Quaternion.Conjugate(q));
            else if (index < car.CornerCells.Count) Struck[car.CornerCells[index]] = Struck.GetValueOrDefault(car.CornerCells[index]) + push;
        }

        void Hold(Vector3 corner, in Plane solid)
        {
            Vector3 from = Vector3.Transform(corner - car.Center, q), moves = speed + Vector3.Cross(spin, from);
            float gap = Vector3.Dot(at + from - solid.Point, solid.Normal), into = Vector3.Dot(moves, solid.Normal);
            // Up to it, but no further, or out of it.
            float wants = gap > 0f ? -gap / h : MathF.Min(PushesOut, MathF.Max(0f, -gap - Deep) * 0.2f / h);
            if (into >= wants) return;
            float press = (wants - into) * Heavy(from, solid.Normal);
            Push(from, solid.Normal * press);
            moves = speed + Vector3.Cross(spin, from);
            Vector3 slides = moves - solid.Normal * Vector3.Dot(moves, solid.Normal);
            if (slides.Length() is not (> 1e-4f and var fast)) return;
            slides /= fast;
            Push(from, slides * -MathF.Min(rules.Scrape * press, fast * Heavy(from, slides)));
        }
    }

    /// <summary>Wedged between two things its corners are pushed to and fro against each other, which isn't a hit: only what they do together counts.</summary>
    private void Share(Vector3 together, float each)
    {
        if (each <= 0f) return;
        float counts = MathF.Min(1f, together.Length() / each);
        foreach (var cell in Struck.Keys.ToList()) Struck[cell] *= counts;
        foreach (var fixture in Fixtures) fixture.Pushed *= counts;
    }

    /// <summary>Pushes a car at a point, from its centre of mass.</summary>
    internal static void Push(CarLayout car, ref Vector3 speed, ref Vector3 spin, Quaternion q, Vector3 from, Vector3 impulse)
    {
        speed += impulse / car.Mass;
        spin += Loosely(car, Vector3.Cross(from, impulse), q);
    }

    /// <summary>How hard a push it takes at a point to make that go 1 m/s faster.</summary>
    internal static float Heavy(CarLayout car, Quaternion q, Vector3 from, Vector3 way)
    {
        Vector3 about = Vector3.Cross(from, way);
        return 1f / (1f / car.Mass + Vector3.Dot(about, Loosely(car, about, q)));
    }

    private static Vector3 Loosely(CarLayout car, Vector3 push, Quaternion q) => Vector3.Transform(Vector3.TransformNormal(Vector3.Transform(push, Quaternion.Conjugate(q)), car.InverseInertia), q);

    /// <summary>Finds what each wheel stands on and what each corner is about to hit.</summary>
    private void LookAround(Quaternion q, Vector3 origin, Vector3 speed, Vector3 spin, Vector3 center, Vector3 fall, float dt, Look look, bool probeHull)
    {
        Vector3 up = Vector3.Transform(Vector3.UnitY, q);
        for (int i = 0; i < car.Wheels.Count; i++)
        {
            Vector3 from = Vector3.Transform(car.Wheels[i].At - origin, q) + up * Over;
            float most = Over + rules.SprungDrop + rules.WheelRadius + speed.Length() * dt + 0.1f;
            _under[i] = look(from, -up, most, out float far, out var normal) ? new Plane(from - up * far, normal) : null;
        }
        _touching.Clear();
        if (!probeHull) return;
        for (int i = 0; i < car.Corners.Count; i++) Feel(car.Corners[i], null, i);
        foreach (var fixture in Fixtures)
        foreach (var point in fixture.Points) Feel(point, fixture, 0);

        void Feel(Vector3 corner, CarFixture? fixture, int index)
        {
            Vector3 at = Vector3.Transform(corner - origin, q), out_ = at - center, moves = speed + Vector3.Cross(spin, out_);
            _solid.Clear();
            if (moves.Length() is > 0.05f and var fast) Find(at, moves / fast, fast * dt);
            if (fall.Length() is > 1e-3f and var falls) Find(at, fall / falls, MathF.Max(0f, Vector3.Dot(moves, fall / falls)) * dt);
            foreach (var plane in _solid) _touching.Add((corner, plane, fixture, index));

            void Find(Vector3 point, Vector3 way, float moving)
            {
                // Only the side that goes ahead.
                if (Vector3.Dot(out_, way) <= 0f) return;
                if (!look(point - way * Inside, way, Inside + moving + 0.1f, out float far, out var normal) || Vector3.Dot(normal, way) >= 0f) return;
                foreach (var known in _solid) if (Vector3.Dot(known.Normal, normal) > 0.95f) return;
                _solid.Add(new Plane(point + way * (far - Inside), normal, ProbeOwner.Slot, ProbeOwner.Crossing));
            }
        }
    }

    private static Quaternion Turn(in Quaternion<double> q) => new((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);
}
