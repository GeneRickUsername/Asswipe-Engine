using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>Which sound the game's own events make (<c>- type: soundCues</c>, id <see cref="DefaultId"/>). Anything unset is silent.</summary>
public sealed class SoundCuesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")]
    public string ID { get; set; } = DefaultId;

    // ---- walking. Surfaces can bring their own step (AcousticMaterialPrototype.Footstep).
    public ProtoId<SoundPrototype> Footstep;
    public ProtoId<SoundPrototype> Land;
    /// <summary>Slowest speed (m/s) that makes a step, and the speed of a full-volume one.</summary>
    public float StepMinSpeed = 0.4f;
    public float StepFullSpeed = 6f;
    public float StepMinVolume = 0.3f;
    /// <summary>Step volume while fully crouched.</summary>
    public float SneakVolume = 0.25f;
    /// <summary>Falling speed (m/s) that makes a landing heard, and that of a full-volume one.</summary>
    public float LandMinSpeed = 1.5f;
    public float LandFullSpeed = 9f;

    // ---- guns
    /// <summary>By ammo; <see cref="Shot"/> for the rest.</summary>
    public Dictionary<string, ProtoId<SoundPrototype>> AmmoShots = new();
    public ProtoId<SoundPrototype> Shot;
    public ProtoId<SoundPrototype> DryFire;
    public Dictionary<FirearmStep, ProtoId<SoundPrototype>> StepStarted = new();
    public Dictionary<FirearmStep, ProtoId<SoundPrototype>> StepDone = new();

    // ---- fighting
    public ProtoId<SoundPrototype> Swing;
    public ProtoId<SoundPrototype> HeavySwing;
    /// <summary>Height above the feet (m) a swing is heard from.</summary>
    public float SwingHeight = 1.3f;
    public Dictionary<WoundKind, ProtoId<SoundPrototype>> Wounds = new();
    /// <summary>Damage of a full-volume hit.</summary>
    public float HitFullDamage = 40f;
    public Dictionary<DefenseOutcome, ProtoId<SoundPrototype>> Defenses = new();
    /// <summary>Force of a full-volume parry or block.</summary>
    public float DefenseFullForce = 25f;
    public float MinHitVolume = 0.35f;
    public ProtoId<SoundPrototype> BodyImpact;
    /// <summary>Speed (m/s) of a full-volume body slam.</summary>
    public float ImpactFullSpeed = 9f;
    /// <summary>A body part touching something (hands and feet make a step instead).</summary>
    public ProtoId<SoundPrototype> BodyTap;
    /// <summary>Speed (m/s) of a full-volume touch, and the volume of the softest.</summary>
    public float ContactFullSpeed = 6f;
    public float ContactMinVolume = 0.15f;

    // ---- things and machines
    public ProtoId<SoundPrototype> ItemPickup;
    public ProtoId<SoundPrototype> ItemDrop;
    public ProtoId<SoundPrototype> ControlPress;
    public ProtoId<SoundPrototype> ControlRelease;
    public ProtoId<SoundPrototype> ControlDetent;
    public ProtoId<SoundPrototype> ItemVended;
}
