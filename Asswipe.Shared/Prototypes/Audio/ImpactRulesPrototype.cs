using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>How loose things and ships sound when they hit something (<c>- type: impactRules</c>, id <see cref="DefaultId"/>).
/// What each material sounds like is <see cref="AcousticMaterialPrototype.Knock"/>.</summary>
public sealed class ImpactRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")]
    public string ID { get; set; } = DefaultId;

    // ---- loose things
    /// <summary>Slowest hit (m/s) that is heard, that of a full-volume one, and the volume of the softest.</summary>
    public float MinSpeed = 0.6f, FullSpeed = 8f, MinVolume = 0.08f;
    /// <summary>What a thing of full volume and unchanged pitch weighs (kg). Lighter ones are quieter and higher, heavier ones lower.</summary>
    public float FullMass = 5f;
    /// <summary>How much weight does to the volume and to the pitch: the power of its share of <see cref="FullMass"/>.</summary>
    public float MassVolume = 0.3f, MassPitch = 0.12f;
    public float MinPitch = 0.6f, MaxPitch = 1.6f;
    /// <summary>What a thing is made of when nothing says so.</summary>
    public ProtoId<AcousticMaterialPrototype> DefaultObject;
    /// <summary>What someone hit by a thing is made of.</summary>
    public ProtoId<AcousticMaterialPrototype> Body;
    /// <summary>Knocks quieter than this aren't played.</summary>
    public float Silent = 0.02f;
    /// <summary>Seconds before the same thing is heard again.</summary>
    public float Cooldown = 0.12f;
    /// <summary>Things farther than this (m) from the listener aren't followed.</summary>
    public float Range = 60f;

    // ---- many at once
    /// <summary>Metres within which knocks of one frame become one, louder.</summary>
    public float MergeDistance = 1.5f;
    /// <summary>The most knocks that play at once after a quiet moment, and how many a second when it goes on.</summary>
    public int Burst = 5;
    public float PerSecond = 20f;

    // ---- ships
    /// <summary>From the softest on.</summary>
    public List<ShipCrashSound> Ship = new();
    public float ShipMinSpeed = 0.4f, ShipFullSpeed = 25f, ShipMinVolume = 0.25f;
    /// <summary>The hull's box (m^3) of a ship at unchanged pitch, and how much its size does to the pitch.</summary>
    public float ShipFullSize = 150f, ShipSizePitch = 0.12f;
    /// <summary>The pitch at which what a ship hits answers.</summary>
    public float StruckPitch = 0.6f;
    /// <summary>Seconds before the same ship is heard hitting something again.</summary>
    public float ShipCooldown = 0.25f;
    /// <summary>How far (s) at the speed lost, and how far besides (m), a hull that stopped looks for what stopped it. Reports of other clients' ships come late.</summary>
    public float ShipLookSeconds = 0.1f, ShipLook = 0.4f;
    /// <summary>How far (m) a crash is felt through what the ship hit, where no air brings it. Aboard a ship it is heard everywhere.</summary>
    public float StruckReach = 40f;
    /// <summary>How far (m) into the room from the wall that passes a crash on it is heard from.</summary>
    public float WallInset = 0.3f;

    // ---- hulls that slide along something
    /// <summary>What that sounds like outside along something without a <see cref="AcousticMaterialPrototype.Scrape"/> of its own, and aboard. Both loop.</summary>
    public ProtoId<SoundPrototype> ScrapeOutside, ScrapeAboard;
    /// <summary>Slowest slide (m/s) that is heard, that of a full-volume one, and the volume of the softest.</summary>
    public float ScrapeMinSpeed = 0.3f, ScrapeFullSpeed = 20f, ScrapeMinVolume = 0.15f;
    /// <summary>Seconds between two looks at what a hull touches, and over which the loudness follows the speed.</summary>
    public float ScrapeLook = 0.1f, ScrapeSmooth = 0.12f;
    /// <summary>How much farther (m) than a ship keeps from solid things still counts as touching.</summary>
    public float ScrapeReach = 0.15f;

    /// <param name="speed">Along the surface (m/s).</param>
    public float ScrapeLevel(float speed) => speed < ScrapeMinSpeed ? 0f : Between(speed, ScrapeFullSpeed, ScrapeMinVolume);

    /// <summary>How loud something of this weight (kg) is at this speed (m/s), 0..1.</summary>
    public float Volume(float speed, float mass) =>
        Between(speed, FullSpeed, MinVolume) * MathF.Min(1f, MathF.Pow(MathF.Max(mass, 1e-3f) / MathF.Max(FullMass, 1e-3f), MassVolume));

    public float Pitch(float mass) => Math.Clamp(MathF.Pow(MathF.Max(FullMass, 1e-3f) / MathF.Max(mass, 1e-3f), MassPitch), MinPitch, MaxPitch);

    public float ShipVolume(float speed) => Between(speed, ShipFullSpeed, ShipMinVolume);

    /// <param name="size">Of the hull's box (m^3).</param>
    public float ShipPitch(float size) => Math.Clamp(MathF.Pow(MathF.Max(ShipFullSize, 1e-3f) / MathF.Max(size, 1e-3f), ShipSizePitch), MinPitch, MaxPitch);

    /// <summary>What a ship sounds like that hits something at this speed. Null when that is too soft.</summary>
    public ShipCrashSound? ShipSound(float speed) => speed < ShipMinSpeed ? null : Ship.Where(s => s.From <= speed).MaxBy(s => s.From);

    private static float Between(float speed, float full, float least) => least + (1f - least) * Math.Clamp(speed / MathF.Max(full, 1e-3f), 0f, 1f);
}
