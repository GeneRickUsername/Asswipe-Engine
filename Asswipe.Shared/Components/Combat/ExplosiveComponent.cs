using System;
using Arch.Core;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>What can detonate an <see cref="ExplosiveComponent"/>.</summary>
[Flags]
public enum DetonationTrigger : byte
{
    None = 0,
    /// <summary>Detonates when <see cref="ExplosiveComponent.TimerSeconds"/> counts down to zero while armed.</summary>
    Timer = 1,
    /// <summary>Detonates when <see cref="ExplosiveComponent.PenetratedMeters"/> reaches <see cref="ExplosiveComponent.PenetrationLimitMeters"/> or the projectile stops.</summary>
    Penetration = 2,
    /// <summary>Both timer and penetration triggers active (whichever fires first, or APHE delay fuse when FuseOnPenetration is true).</summary>
    Both = Timer | Penetration,
}

/// <summary>
/// TNT-equivalent explosive charge that detonates on a timer, a penetration/impact limit, or both
/// (including APHE-style penetration-armed delay fuses).
/// </summary>
public struct ExplosiveComponent : IComponent
{
    /// <summary>Explosive yield in kilograms of TNT equivalent (e.g. 0.06 frag grenade, 0.25 40mm/RPG, 1.0 C4, 10 artillery).</summary>
    public float TntKg;
    public DetonationTrigger Trigger;
    /// <summary>When true with Trigger.Both, penetrating a target arms the TimerSeconds delay fuse (APHE behavior).</summary>
    public bool FuseOnPenetration;
    /// <summary>Whether the fuse timer is currently counting down.</summary>
    public bool Armed;
    /// <summary>Remaining fuse time in seconds.</summary>
    public float TimerSeconds;
    /// <summary>Cumulative penetration distance (m) before detonation triggers.</summary>
    public float PenetrationLimitMeters;
    /// <summary>Number of fragmentation rays cast on detonation (0 = pure concussive blast).</summary>
    public int ShrapnelCount;
    /// <summary>Base piercing damage per shrapnel fragment.</summary>
    public float ShrapnelDamage;
    /// <summary>Whether the entity is despawned immediately upon detonation.</summary>
    public bool DestroyOnDetonate;

    [YamlIgnore] public float PenetratedMeters;
    [YamlIgnore] public bool Detonated;
    [YamlIgnore] public Entity Owner;

    public ExplosiveComponent()
    {
        TntKg = 0.25f;
        Trigger = DetonationTrigger.Timer;
        FuseOnPenetration = false;
        Armed = false;
        TimerSeconds = 3.0f;
        PenetrationLimitMeters = 0.12f;
        ShrapnelCount = 16;
        ShrapnelDamage = 26f;
        DestroyOnDetonate = true;
    }
}
