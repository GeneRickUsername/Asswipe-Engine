using System.Numerics;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Cars;

/// <summary>How what people build with wheels drives (<c>- type: carRules</c>).</summary>
public sealed class CarRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    // ---- wheels
    /// <summary>Radius and width of a wheel (m).</summary>
    public float WheelRadius = 0.5f, WheelWidth = 0.3f;
    /// <summary>How far (m) under the middle of its block a wheel hangs with no weight on it: on suspension, and without.</summary>
    public float SprungDrop = 0.4f, RigidDrop = 0.12f;
    /// <summary>How far (m) it can be pushed up from there before it hits its stop.</summary>
    public float SprungTravel = 0.35f, RigidTravel = 0.05f;
    /// <summary>How often a second the car would bounce on its springs, and how much of that is damped (1: all).</summary>
    public float SprungBounce = 1.6f, SprungDamping = 0.45f, RigidBounce = 5f, RigidDamping = 0.6f;
    /// <summary>Hitting the stop is this many times stiffer.</summary>
    public float StopStiffness = 12f;
    /// <summary>Share of the weight on a tyre that it can push with along and across the ground.</summary>
    public float Grip = 1.05f;
    /// <summary>Share of its weight that keeps slowing a rolling car.</summary>
    public float Rolling = 0.012f;
    /// <summary>What the brakes can do at most, as a share of the weight.</summary>
    public float Brake = 1.2f;
    /// <summary>Degrees the front wheels turn when it stands, when it is fast, and how fast that is (m/s).</summary>
    public float SteerSlow = 32f, SteerFast = 7f, Fast = 25f;

    // ---- body
    /// <summary>Force (N) of the air at 1 m/s. It grows with the square of the speed.</summary>
    public float Drag = 1.6f;
    /// <summary>Friction of the body on what it scrapes along.</summary>
    public float Scrape = 0.5f;
    /// <summary>Fastest it turns over (radians a second).</summary>
    public float MostTurning = 8f;
    /// <summary>Parts of a tick it is worked out in.</summary>
    public int Steps = 4;
    /// <summary>Slower than this (m/s) for <see cref="RestAfter"/> seconds, it stands still.</summary>
    public float RestSpeed = 0.05f, RestAfter = 0.5f;
    /// <summary>Seconds over which jolts are evened out for whoever is aboard.</summary>
    public float FeelTime = 0.1f;

    // ---- engine
    /// <summary>Turns a minute: idling, where the clutch lets go, where it changes up and down, and the most.</summary>
    public float IdleRevs = 850f, LaunchRevs = 2200f, UpRevs = 5200f, DownRevs = 2000f, MostRevs = 6000f;
    /// <summary>Nm the engine gives at some revs (x), with full gas (y).</summary>
    public List<Vector2> Torque = [new(0, 90), new(1000, 140), new(2500, 200), new(4000, 220), new(5200, 195), new(6000, 150), new(6500, 0)];
    /// <summary>Nm it holds back with at the most revs, with no gas.</summary>
    public float Holds = 60f;
    /// <summary>How often the engine turns for one turn of the wheels, by gear, and backwards.</summary>
    public List<float> Gears = [13.5f, 8f, 5.4f, 3.9f];
    public float Backwards = 13f;
    /// <summary>Seconds to change gear, and to start.</summary>
    public float ShiftTime = 0.2f, StartTime = 0.8f;
    /// <summary>How fast the revs follow (1/s) when nothing but the gas moves them.</summary>
    public float RevsFollow = 6f;

    // ---- fuel
    public string Fuel = "Gasoline";
    /// <summary>Litres an hour when idling, and litres for each kWh it works.</summary>
    public float IdleBurn = 1.5f, WorkBurn = 0.6f;
    /// <summary>The entity that holds what is in a tank block.</summary>
    public string Tank = "CarTankFuel";
    /// <summary>Without fuel the starter turns the engine over for this long (s), and gives up.</summary>
    public float CrankTime = 4f;
    /// <summary>From this speed (m/s) on, what the front of a car hits a person with throws them over. Slower, it only pushes them along.</summary>
    public float KnockSpeed = 4f;
    /// <summary>How much faster than the car whoever it knocks over flies off, and how much of the speed also goes up, as shares of it.</summary>
    public float Throws = 0.15f, Lifts = 0.25f;
    /// <summary>How big (m) someone is for a car.</summary>
    public float PersonRadius = 0.3f, PersonHeight = 1.7f;
    /// <summary>From this speed (m/s) on things that lie about are knocked away, how big (m) they are for that, and how much of the speed goes up.</summary>
    public float KnockItemSpeed = 1.5f, ItemRadius = 0.2f, ItemLifts = 0.4f;
    /// <summary>What a wheel of a car looks like: an entity whose model turns about its X.</summary>
    public string WheelView = "CarWheelView";
    /// <summary>What an engine sounds like at <see cref="SoundRevs"/>, and how loud (0..1) with no gas.</summary>
    public ProtoId<SoundPrototype> Sound = "CarEngine";
    public float SoundRevs = 1000f, SoundIdle = 0.45f;

    // ---- becoming a car
    /// <summary>Fewest wheels, and most blocks, of something that drives.</summary>
    public int LeastWheels = 3, MostBlocks = 600;
    /// <summary>How far (m) over the highest block someone still counts as aboard, and how far round the sides.</summary>
    public float Headroom = 1.6f, Side = 0.1f;
    /// <summary>Seconds it has to stand still, off and empty, before it is only blocks again.</summary>
    public float ParkAfter = 2f;
    /// <summary>Seconds between two reports of a car that moves.</summary>
    public float Report = 0.05f;
    /// <summary>A level on a net at which it is on, and the one that is a pedal or the wheel at its end.</summary>
    public float On = 0.6f, Full = 1.2f;
}
