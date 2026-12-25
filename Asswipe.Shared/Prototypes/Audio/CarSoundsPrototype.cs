using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>What the wheels, brakes and springs of cars sound like (<c>- type: carSounds</c>, id <see cref="DefaultId"/>). Anything unset is silent. The engine is in the car rules.</summary>
public sealed class CarSoundsPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    // ---- wheels. All of these loop.
    /// <summary>Rolling and sliding on something that has no sound of its own for it (acousticMaterial).</summary>
    public ProtoId<SoundPrototype> Roll, Skid;
    /// <summary>From this speed (m/s) on rolling is heard, and at the other it is as loud and high as it gets.</summary>
    public float RollFrom = 0.3f, RollFull = 25f;
    /// <summary>How fast its sound plays, slow and at full speed.</summary>
    public float RollSlow = 0.7f, RollFast = 1.4f;
    /// <summary>How loud sliding is while the car hardly moves and its wheels spin, and the speed (m/s) at which it is loudest.</summary>
    public float SkidLeast = 0.35f, SkidFull = 12f;
    public float SkidSlow = 0.85f, SkidFast = 1.15f;
    /// <summary>How much the wheels have to slide (0..1, as in CarComponent.Slip) to be heard, and to be loudest. Full brakes are about 0.3.</summary>
    public float SkidFrom = 0.1f, SkidWhole = 0.5f;

    // ---- brakes
    /// <summary>The pads on their discs, and how they squeal just before the car stands. Both loop.</summary>
    public ProtoId<SoundPrototype> Brake, Squeal;
    /// <summary>The speed (m/s) at which braking is loudest, and those between which it squeals.</summary>
    public float BrakeFull = 15f, SquealFrom = 0.4f, SquealTo = 4f;

    // ---- springs
    /// <summary>A wheel that is pushed up hard, one that hits its stop, and a spring that gives or stretches a long way.</summary>
    public ProtoId<SoundPrototype> Thud, Stop, Creak;
    /// <summary>How fast (m/s) a wheel has to be pushed up for a thud, and for the loudest.</summary>
    public float ThudFrom = 0.7f, ThudFull = 3.5f;
    /// <summary>So near its stop (m) a wheel hits it.</summary>
    public float StopNear = 0.02f;
    /// <summary>How far (m) a spring has to move one way for a creak, and for the loudest.</summary>
    public float CreakFrom = 0.06f, CreakFull = 0.3f;
    /// <summary>Volume of the softest of these.</summary>
    public float Least = 0.2f;

    // ---- all of them
    /// <summary>Seconds over which wheel speeds are evened out, over which loops swell and fade, and how often it is looked up what the wheels are on.</summary>
    public float Evens = 0.05f, Swells = 0.12f, Looks = 0.15f;
    /// <summary>Farther from the listener than this (m) no car is looked after.</summary>
    public float Reach = 200f;

    /// <summary>How loud rolling is (0..1).</summary>
    public float RollLevel(float speed) => speed <= RollFrom ? 0f : MathF.Sqrt(Share(speed - RollFrom, RollFull - RollFrom));
    /// <summary>How loud sliding is.</summary>
    public float SkidLevel(float slides, float speed) => slides <= SkidFrom ? 0f : MathF.Sqrt(Share(slides - SkidFrom, SkidWhole - SkidFrom)) * float.Lerp(SkidLeast, 1f, Share(speed, SkidFull));
    public float BrakeLevel(float brake, float speed) => Math.Clamp(brake, 0f, 1f) * MathF.Sqrt(Share(speed, BrakeFull));
    /// <summary>Loudest in the middle between its two speeds.</summary>
    public float SquealLevel(float brake, float speed) => speed <= SquealFrom || speed >= SquealTo ? 0f : Math.Clamp(brake, 0f, 1f) * MathF.Sin(MathF.PI * (speed - SquealFrom) / (SquealTo - SquealFrom));

    public static float Share(float of, float full) => Math.Clamp(of / MathF.Max(full, 1e-3f), 0f, 1f);
}
