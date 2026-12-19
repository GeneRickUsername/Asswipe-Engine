using Asswipe.Shared.Components.Combat;

namespace Asswipe.Shared.Combat;

[Flags]
public enum HitFlags : ushort
{
    None = 0,
    /// <summary>The hit kills: the body goes limp.</summary>
    Lethal = 1 << 0,
    /// <summary>Always knock down (sweeps, shield bashes, heavy finishers).</summary>
    Knockdown = 1 << 1,
    /// <summary>Launcher: knockdown with almost no muscle (juggles, explosions).</summary>
    Launch = 1 << 2,
    /// <summary>Hit was blocked by a guard: the impulse went into the shield/weapon arm.</summary>
    Blocked = 1 << 3,
    /// <summary>Glancing/ricochet: only a flinch at most.</summary>
    Glancing = 1 << 4,
    /// <summary>Never escalate past a flinch (scripted, cosmetic).</summary>
    FlinchOnly = 1 << 5,
    /// <summary>Weapon-on-weapon or weapon-on-limb contact in a parry: the limb flinches and takes its damage, but the body is
    /// never stepped, staggered or dropped by it.</summary>
    Contact = 1 << 6
}

