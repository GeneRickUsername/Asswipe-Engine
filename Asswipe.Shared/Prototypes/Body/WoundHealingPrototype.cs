using Asswipe.Shared.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>How wounds of every kind heal, open again and get infected (<c>- type: woundHealing</c>).</summary>
public sealed class WoundHealingPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>Most wounds on one body. Past that the smallest merge.</summary>
    public int Most = 32;
    /// <summary>Damage a second that each limb heals when all its wounds are closed, for a body that doesn't say.</summary>
    public float Rate = 0.15f;
    /// <summary>How fast an open wound that only clotted heals, against a closed one.</summary>
    public float Clotted = 0.5f;
    /// <summary>The same for one that was closed badly, and what each step of better work adds.</summary>
    public float Botched = 0.6f, PerCare = 0.25f;
    /// <summary>Seconds after it was last hurt before a wound heals.</summary>
    public float Rest = 1.5f;
    /// <summary>A wound deeper than this (m) that nobody closed well leaves a scar.</summary>
    public float ScarDepth = 0.02f;

    /// <summary>A blow of this much damage on the same bone opens a clotted wound again, and one of so much a closed one.</summary>
    public float ReopenBlow = 8f, ReopenClosedBlow = 25f;
    /// <summary>Wounds with less damage than this stay shut.</summary>
    public float ReopenLeast = 6f;
    /// <summary>Running at this share of full speed for so many seconds opens a clotted wound on the legs or the trunk again.</summary>
    public float RunShare = 0.8f, RunSeconds = 20f;
    /// <summary>What a wound that opened again bleeds, against when it was new.</summary>
    public float ReopenBleed = 0.5f;

    /// <summary>Dirt (0..1) a minute that an open wound takes in from the floor, and from something spilled there.</summary>
    public float FloorDirt = 0.5f, MessDirt = 2f;
    /// <summary>How near the floor (m) a wound has to be for that.</summary>
    public float FloorReach = 0.25f;
    /// <summary>A wound this dirty (0..1) gets infected after so many seconds.</summary>
    public float DirtyAt = 0.3f, InfectSeconds = 600f;
    /// <summary>What an infected wound puts in the blood, in litres a second for a wound of 10 damage at its dirtiest.</summary>
    public string Toxin = string.Empty;
    public float ToxinRate = 0.0002f;

    /// <summary>What each kind of missile leaves in the hole it makes.</summary>
    public Dictionary<DamageType, StuckMissile> Missiles = [];
}

/// <summary>A missile that stays in the body, unless it goes faster (m/s) than <see cref="Through"/> and comes out again.</summary>
public sealed class StuckMissile
{
    public string Name = string.Empty;
    public float Through = float.MaxValue;
}
