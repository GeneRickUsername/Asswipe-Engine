using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;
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

    // ---- treads
    /// <summary>Radius of a tread's rollers, how far (m) under the middle of their block they hang with no weight on them, and how far they can be pushed up.</summary>
    public float TreadRadius = 0.35f, TreadDrop = 0.4f, TreadTravel = 0.25f;
    public float TreadBounce = 2.2f, TreadDamping = 0.6f;
    /// <summary>As <see cref="Grip"/> and <see cref="Rolling"/> are for wheels.</summary>
    public float TreadGrip = 1.5f, TreadRolling = 0.03f;

    // ---- legs
    /// <summary>How far (m) under the middle of its block a leg's foot is with the engine off, and on.</summary>
    public float LegKneels = 0.55f, LegStands = 1.5f;
    public float LegBounce = 1.6f, LegDamping = 0.7f;
    /// <summary>What one leg can carry (kg).</summary>
    public float LegLifts = 900f;
    /// <summary>How fast it walks (m/s), how hard its legs push for that (m/s^2), and how much of the weight on a foot holds it.</summary>
    public float LegSpeed = 5f, LegPush = 7f, LegGrip = 1.3f;
    /// <summary>How fast legs right it (radians a second).</summary>
    public float LegBalance = 6f;

    // ---- hover pads
    /// <summary>How far (m) under the middle of a pad's block the ground or the water is when it hovers, when it lies on the ground, and when it floats with the engine off.</summary>
    public float PadHovers = 1.4f, PadLies = 0.5f, PadFloats = 0.15f;
    public float PadBounce = 0.9f, PadDamping = 0.6f;
    /// <summary>What one pad can carry (kg).</summary>
    public float PadLifts = 600f;
    /// <summary>How hard pads push ahead (m/s^2), and how fast they get it at most (m/s).</summary>
    public float PadPush = 6f, PadSpeed = 28f;
    /// <summary>How hard they hold it from sliding aside and brake, how hard they slow it with no gas (m/s^2), and how slow (m/s) it is held in its place.</summary>
    public float PadGrip = 4f, PadCoasts = 0.6f, PadCreeps = 0.5f;

    // ---- all of those
    /// <summary>How fast each turns it (radians a second), and the speed (m/s) at which that is half as fast.</summary>
    public float TreadTurns = 1.1f, LegTurns = 1.3f, PadTurns = 1.2f, TurnEases = 14f;
    /// <summary>Seconds to get up when the engine starts, or down.</summary>
    public float RaiseTime = 1.5f;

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
    /// <summary>How much of the speed someone who already lies there is lifted with, as a share of it.</summary>
    public float Rolls = 0.12f;
    /// <summary>From this speed (m/s) on a hit hurts, and by this much for each m/s more, every part of the body that the car touches.</summary>
    public float HurtSpeed = 4f, HurtPerSpeed = 4.5f;
    /// <summary>From this speed (m/s) on it tears the body open and can take limbs off.</summary>
    public float MangleSpeed = 14f;
    /// <summary>The harm it does under and over that speed.</summary>
    public ProtoId<DamagePrototype> Crushes = DamagePrototype.Crushing, Mangles = "Mangling";
    /// <summary>How near (m) the middle of a body part has to be to be hit, and how many parts are at most.</summary>
    public float HurtReach = 0.3f;
    public int MostHurt = 6;
    /// <summary>How big (m) someone is for a car.</summary>
    public float PersonRadius = 0.3f, PersonHeight = 1.7f;
    /// <summary>From this speed (m/s) on things that lie about are knocked away, how big (m) they are for that, and how much of the speed goes up.</summary>
    public float KnockItemSpeed = 1.5f, ItemRadius = 0.2f, ItemLifts = 0.4f;
    /// <summary>What a wheel of a car looks like: an entity whose model turns about its X.</summary>
    public string WheelView = "CarWheelView";
    /// <summary>What a tread's rollers, one plate of its track, a hover pad, and the thigh, shin and foot of a leg look like. The bones run along their Y.</summary>
    public string TreadView = "CarTreadView", PlateView = "CarTrackPlateView", PadView = "CarPadView", ThighView = "CarThighView", ShinView = "CarShinView", FootView = "CarFootView";
    /// <summary>Metres from one plate of a track to the next.</summary>
    public float PlateEvery = 0.25f;
    /// <summary>Length (m) of the thigh and shin, how far the hip is under the middle of its block, how far out the foot stands, and how high its ankle is.</summary>
    public float Thigh = 0.9f, Shin = 0.95f, HipDrop = 0.2f, FootOut = 0.25f, Ankle = 0.1f;
    /// <summary>A foot that is this far (m) from where it should stand takes a step, so many seconds long and so high (m).</summary>
    public float Stride = 0.45f, StepTime = 0.22f, StepHeight = 0.3f;
    /// <summary>Degrees pads lean at full gas.</summary>
    public float PadLeans = 14f;
    /// <summary>What an engine sounds like at <see cref="SoundRevs"/>, and how loud (0..1) with no gas.</summary>
    public ProtoId<SoundPrototype> Sound = "CarEngine";
    public float SoundRevs = 1000f, SoundIdle = 0.6f;

    // ---- what is bolted on
    /// <summary>Seconds a hit is spread over for the bolts: the shorter, the harder it pulls at them.</summary>
    public float BoltGives = 0.1f;
    /// <summary>Degrees something leans that is about to come off.</summary>
    public float BoltLeans = 10f;
    /// <summary>How high over the seat (m) the head of whoever sits there is, and what they weigh (kg).</summary>
    public float SitterHeight = 0.9f, SitterWeighs = 80f;
    /// <summary>What a block of a car takes without harm when it hits something, and what breaks a whole one at once (N).</summary>
    public float BlockHolds = 30000f, BlockBreaks = 130000f;
    /// <summary>Everyone is told of a block's integrity in steps of this.</summary>
    public float TellStep = 0.05f;
    /// <summary>A ship that is stopped by less than this (m/s) all at once doesn't pull at what is bolted to it.</summary>
    public float ShipJolt = 3f;
    /// <summary>What came off tumbles for this long (s) at most.</summary>
    public float TumbleTime = 20f;
    /// <summary>What it sounds like when bolts bend, and when they break.</summary>
    public ProtoId<SoundPrototype> BoltBends = "ShipBump", BoltBreaks = "ShipCrash";

    /// <summary>What came off goes back to where it was when that is within this far (m) of where it lies.</summary>
    public float BoltsBack = 6f;

    /// <summary>Something loose falls off a car that takes this much speed (m/s) from under it, more than friction gives it.</summary>
    public float LooseSlips = 1f;
    /// <summary>Someone who slides something loose pulls with this force (N) at most, and it goes this fast (m/s) at most.</summary>
    public float DragForce = 1200f, DragSpeed = 2f;
    /// <summary>How much faster (m/s) it goes for each metre it is behind, and how far (m) from whoever pulls it stays clear.</summary>
    public float DragFollows = 5f, DragClear = 0.35f;

    // ---- what harm does to the inside of a machine
    /// <summary>How likely each part is to come off its board, and each soldered wire end to come loose, while the machine loses all of its integrity.</summary>
    public float PartsLost = 0.5f, WiresLost = 0.7f;
    /// <summary>Below this integrity its hooks make bad contact now and then.</summary>
    public float GlitchesBelow = 0.75f;
    /// <summary>How often a second that happens with next to no integrity left, and for how long at least and at most (s).</summary>
    public float Glitches = 1.5f, GlitchLeast = 0.1f, GlitchMost = 0.5f;

    // ---- becoming a car
    /// <summary>Fewest wheels, treads, legs and hover pads together, and most blocks, of something that drives.</summary>
    public int LeastWheels = 3, MostBlocks = 600;
    /// <summary>Two legs are enough.</summary>
    public int LeastLegs = 2;
    /// <summary>How far (m) over the highest block someone still counts as aboard, and how far round the sides.</summary>
    public float Headroom = 1.6f, Side = 0.1f;
    /// <summary>How far (m) past the edge of its blocks someone aboard can be before they are off it, and how far under the top of one someone can lie to get on it.</summary>
    public float Edge = 0.3f, LieGive = 0.3f;
    /// <summary>Seconds it has to stand still, off and empty, before it is only blocks again.</summary>
    public float ParkAfter = 2f;
    /// <summary>Seconds between two reports of a car that moves.</summary>
    public float Report = 0.05f;
    /// <summary>A level on a net at which it is on, and the one that is a pedal or the wheel at its end.</summary>
    public float On = 0.6f, Full = 1.2f;
}
