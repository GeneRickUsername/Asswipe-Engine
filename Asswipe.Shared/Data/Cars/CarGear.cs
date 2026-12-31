using System.Numerics;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Prototypes.Cars;

namespace Asswipe.Shared.Data.Cars;

/// <summary>What the gear of a car that isn't a wheel is asked to do.</summary>
/// <param name="Gas">-1 full backwards to 1 full ahead.</param>
/// <param name="Powered">An engine runs.</param>
public readonly record struct CarAsks(float Steer = 0f, float Gas = 0f, float Brake = 0f, bool Powered = false);

/// <summary>
/// The treads, legs and hover pads of a car. All of them turn it by moving their two sides differently. Treads take their force from
/// the axles as wheels do. Legs and pads only need an engine that runs: without one, legs kneel and pads sink, though pads still float.
/// </summary>
public sealed class CarGear(CarLayout car, CarRulesPrototype rules)
{
    private readonly record struct Ground(Vector3 Point, Vector3 Normal, bool Wet);

    /// <summary>It looks from this far (m) over a block's middle, so that a step it is already on still counts.</summary>
    private const float Over = 0.4f;
    /// <summary>The ground has to face it at least this much to carry it.</summary>
    private const float Faces = 0.3f;

    private readonly Ground?[] _under = new Ground?[car.Gear.Count];
    private readonly int _treads = car.Gear.Count(g => g.Part == CarPart.Tread), _legs = car.Gear.Count(g => g.Part == CarPart.Leg), _pads = car.Gear.Count(g => g.Part == CarPart.Pad);

    /// <summary>How far legs and pads have raised it: 0 down, 1 all the way up.</summary>
    public float Lift { get; set; }
    /// <summary>Driven treads that touched the ground last time.</summary>
    public int Pulling { get; private set; }
    /// <summary>A tread, leg or hover pad is supported by solid ground.</summary>
    public bool Touches { get; private set; }
    /// <summary>Water holds it up.</summary>
    public bool Floats { get; private set; }

    /// <summary>It isn't at rest, however slow it is.</summary>
    public bool Busy(in CarAsks asks, bool remote = false) => car.Gear.Count > 0 && (!remote && Floats || Lift != Raised(asks)
        || asks.Powered && (_pads > 0 || _legs > 0 || car.DrivenTreads > 0) && (asks.Steer != 0f || asks.Gas != 0f));

    private float Raised(in CarAsks asks) => asks.Powered && _legs + _pads > 0 ? 1f : 0f;

    /// <summary>How far (m) under the middle of its block something holds its car up.</summary>
    private float Drop(CarPart part, bool wet) => part switch
    {
        CarPart.Tread => rules.TreadDrop + rules.TreadRadius,
        CarPart.Leg => float.Lerp(rules.LegKneels, rules.LegStands, Lift),
        _ => float.Lerp(wet ? rules.PadFloats : rules.PadLies, rules.PadHovers, Lift),
    };

    // Keep the server's suspension height current while a client solves the contacts.
    public void AdvanceLift(in CarAsks asks, float dt)
    {
        float raised = Raised(asks), step = dt / MathF.Max(rules.RaiseTime, 1e-3f);
        Lift = Lift < raised ? MathF.Min(raised, Lift + step) : MathF.Max(raised, Lift - step);
    }

    /// <summary>Finds what is under each, once a tick.</summary>
    /// <param name="fall">What gravity does (m/s^2).</param>
    public void Look(Quaternion q, Vector3 origin, Vector3 speed, Vector3 fall, in CarAsks asks, float dt, CarBody.Look look, CarBody.Water? water)
    {
        (Pulling, Touches, Floats) = (0, false, false);
        if (car.Gear.Count == 0) return;
        AdvanceLift(asks, dt);

        Vector3 up = Vector3.Transform(Vector3.UnitY, q);
        for (int i = 0; i < _under.Length; i++)
        {
            var part = car.Gear[i].Part;
            Vector3 from = Vector3.Transform(car.Gear[i].At - origin, q) + up * Over;
            float most = Over + MathF.Max(Drop(part, false), Drop(part, true)) + fall.Length() / Square(MathF.Tau * Spring(part).Bounce) + speed.Length() * dt + 0.1f;
            bool solid = look(from, -up, most, out float far, out var normal);
            _under[i] = solid ? new Ground(from - up * far, normal, false) : null;
            if (part != CarPart.Pad || water == null || !water(from, out float over, out var wet) || Vector3.Dot(up, wet) < Faces) continue;
            float down = over / Vector3.Dot(up, wet);
            if (down <= most && (!solid || down < far)) _under[i] = new Ground(from - up * down, wet, true);
        }
    }

    private (float Bounce, float Damping) Spring(CarPart part) => part switch
    {
        CarPart.Tread => (rules.TreadBounce, rules.TreadDamping),
        CarPart.Leg => (rules.LegBounce, rules.LegDamping),
        _ => (rules.PadBounce, rules.PadDamping),
    };

    /// <summary>What all of it does in one part of a tick.</summary>
    /// <param name="at">Where the centre of mass is.</param>
    /// <param name="speed">Of the centre of mass.</param>
    /// <param name="torque">Nm on all driven wheels and treads together.</param>
    public void Push(ref Vector3 speed, ref Vector3 spin, Vector3 at, Quaternion q, Vector3 fall, in CarAsks asks, float torque, float h, bool first)
    {
        if (car.Gear.Count == 0) return;
        Vector3 up = Vector3.Transform(Vector3.UnitY, q), forward = Vector3.Transform(car.Forward.Normal(), q);
        float pull = fall.Length();
        Vector3 away = pull > 1e-3f ? -fall / pull : up;
        float turned = Vector3.Dot(spin, up);
        int planted = 0;
        for (int i = 0; i < _under.Length; i++)
        {
            if (_under[i] is not { } ground) continue;
            var gear = car.Gear[i];
            // Legs find their own footing on a slope, and push straight up.
            Vector3 normal = gear.Part == CarPart.Leg ? away : ground.Normal;
            float faces = Vector3.Dot(up, ground.Normal);
            if (faces < Faces || Vector3.Dot(up, normal) < Faces || gear.Part == CarPart.Pad && Lift <= 0f && !ground.Wet) continue;
            Vector3 mount = at + Vector3.Transform(gear.At - car.Center, q);
            float height = Vector3.Dot(mount - ground.Point, ground.Normal) / faces, pressed = Drop(gear.Part, ground.Wet) - height;
            Vector3 from = mount - up * height - at, moves = speed + Vector3.Cross(spin, from);

            var (bounce, damping) = Spring(gear.Part);
            float carries = car.Mass / (gear.Part switch { CarPart.Tread => _treads, CarPart.Leg => _legs, _ => _pads }), swing = MathF.Tau * bounce;
            float force = carries * (swing * swing * pressed - 2f * damping * swing * Vector3.Dot(moves, normal)), most;
            if (gear.Part == CarPart.Tread)
            {
                if (pressed <= 0f) continue;
                force += carries * swing * swing * MathF.Max(0f, pressed - rules.TreadTravel) * rules.StopStiffness;
                most = car.Mass * 4f * MathF.Max(pull, 1f);
            }
            else
            {
                // They hold what they carry just where they are asked to.
                force += carries * pull;
                most = (gear.Part == CarPart.Leg ? rules.LegLifts : rules.PadLifts) * pull;
            }
            float press = Math.Clamp(force, 0f, most) * h;
            if (press <= 0f) continue;
            CarBody.Push(car, ref speed, ref spin, q, from, normal * press);
            if (ground.Wet) Floats = true;
            else Touches = true;
            if (gear.Part == CarPart.Leg) planted++;

            Vector3 ahead = forward - normal * Vector3.Dot(forward, normal);
            if (ahead.LengthSquared() < 1e-4f) continue;
            ahead = Vector3.Normalize(ahead);
            Go(ref speed, ref spin, gear, q, up, normal, ahead, from, turned, press, carries, asks, torque, h, first);
        }
        if (_legs > 1 && planted > 0) Balance(ref spin, up, away, (float)planted / _legs * h);
    }

    private void Go(ref Vector3 speed, ref Vector3 spin, in CarLayout.Runner gear, Quaternion q, Vector3 up, Vector3 normal, Vector3 ahead, Vector3 from, float turned, float press, float carries, in CarAsks asks, float torque, float h, bool first)
    {
        Vector3 aside = Vector3.Cross(normal, ahead);
        // Legs and pads don't tip it over when they push.
        if (gear.Part != CarPart.Tread) from -= up * Vector3.Dot(from, up);
        float fast = Vector3.Dot(speed, ahead);
        bool turns = asks.Powered && (gear.Part != CarPart.Tread || gear.Driven);
        // How a point of it moves when it turns as it should.
        Vector3 turning = turns ? Vector3.Cross(up * -TurnRate(rules, gear.Part, asks.Steer, fast), from) : Vector3.Zero;
        Vector3 off = speed + Vector3.Cross(spin, from) - turning;
        float heavy = CarBody.Heavy(car, q, from, ahead), along, most;
        switch (gear.Part)
        {
            case CarPart.Tread:
                float drives = 0f, slows = (asks.Brake * rules.Brake + rules.TreadRolling) * press;
                if (gear.Driven)
                {
                    if (first) Pulling++;
                    drives = torque / Math.Max(1, car.DrivenWheels + car.DrivenTreads) / rules.WheelRadius * h;
                }
                along = drives + Math.Clamp(-fast * heavy - drives, -slows, slows);
                most = rules.TreadGrip * press;
                break;
            case CarPart.Leg:
                along = (asks.Powered ? asks.Gas * (1f - asks.Brake) * rules.LegSpeed : 0f) * heavy - fast * heavy;
                most = MathF.Min(rules.LegGrip * press, rules.LegPush * carries * h);
                break;
            default:
                float gas = asks.Powered ? asks.Gas : 0f;
                float holds = (MathF.Abs(fast) < rules.PadCreeps && gas == 0f ? rules.PadGrip : rules.PadCoasts) * (gas == 0f ? 1f : 0f) + asks.Brake * rules.PadGrip;
                along = gas * rules.PadPush * MathF.Max(0f, 1f - fast * MathF.Sign(gas) / rules.PadSpeed) * carries * h;
                along += Math.Clamp(-fast * heavy, -holds * carries * h, holds * carries * h);
                most = MathF.Max(rules.PadGrip, rules.PadPush) * carries * h;
                break;
        }
        // One side goes faster than the other. How it rocks is no part of that, or rocking would set it going.
        // The grip aside turns it too, so together they would overdo it. All go by how it turned before any of them pushed: each sees
        // what the last one did otherwise, and those leftovers add up to a push ahead.
        if (gear.Part != CarPart.Tread || turns) along -= 0.5f * carries * Vector3.Dot(Vector3.Cross(up * turned, from) - turning, ahead);
        Vector3 grips = ahead * along - aside * (Vector3.Dot(off, aside) * CarBody.Heavy(car, q, from, aside));
        if (grips.Length() is var pulls && pulls > most) grips *= most / pulls;
        CarBody.Push(car, ref speed, ref spin, q, from, grips);
    }

    /// <summary>How fast it is asked to turn to the right (radians a second). Backwards it turns the way a car would.</summary>
    public static float TurnRate(CarRulesPrototype rules, CarPart part, float steer, float fast) =>
        steer * (part switch { CarPart.Tread => rules.TreadTurns, CarPart.Leg => rules.LegTurns, _ => rules.PadTurns })
        * Math.Clamp(1f + (fast + 0.5f) * 4f, -1f, 1f) / (1f + MathF.Abs(fast) / rules.TurnEases);

    /// <summary>Legs keep it upright, also when there are only two.</summary>
    private void Balance(ref Vector3 spin, Vector3 up, Vector3 away, float h)
    {
        Vector3 tips = spin - away * Vector3.Dot(spin, away);
        spin += (Vector3.Cross(up, away) * Square(rules.LegBalance) - tips * (2f * rules.LegBalance)) * h;
    }

    private static float Square(float v) => v * v;
}
