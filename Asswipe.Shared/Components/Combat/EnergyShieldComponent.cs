using System.Numerics;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Halo-style body-hugging rechargeable energy shield (signature survivability layer of the Ruin Splicers).
/// Conforms tightly to the wearer's actual bone colliders so attackers still have to aim accurately at the body/head.
/// Intercepts incoming damage before armor layers; excess overkill damage (e.g. .50 BMG / 4-gauge) bleeds through
/// into armor and flesh. Any hit resets the recharge timer; breaking the shield imposes a longer reboot delay.
/// </summary>
public struct EnergyShieldComponent : IComponent
{
    /// <summary>Maximum shield capacity (e.g. 60 Light, 110 Medium, 190 Heavy, 320 Powered).</summary>
    public float MaxShield;
    /// <summary>Seconds without taking damage before an intact shield begins recharging.</summary>
    public float RechargeDelay;
    /// <summary>Longer reboot delay (seconds) after the shield fully breaks to 0.</summary>
    public float BrokenRechargeDelay;
    /// <summary>Shield points regenerated per second once recharging starts.</summary>
    public float RechargeRate;
    /// <summary>Visual tint for hit-flash and broken-shield crackle (default Splicer violet).</summary>
    public Vector4 Color;

    // --- Runtime state ---
    /// <summary>Current shield points. Negative means uninitialized (auto-filled to <see cref="MaxShield"/>).</summary>
    [YamlIgnore] public float CurrentShield;
    [YamlIgnore] public float RechargeTimer;
    [YamlIgnore] public bool Broken;
    [YamlIgnore] public float FlashTimer;
    [YamlIgnore] public Vector3D<double> LastHitPoint;
    [YamlIgnore] public Vector3 LastHitNormal;

    public EnergyShieldComponent()
    {
        MaxShield = 110f;
        RechargeDelay = 4.0f;
        BrokenRechargeDelay = 6.5f;
        RechargeRate = 28f;
        Color = new Vector4(0.68f, 0.28f, 1.0f, 0.85f);
        CurrentShield = -1f;
        RechargeTimer = 0f;
        Broken = false;
        FlashTimer = 0f;
        LastHitPoint = default;
        LastHitNormal = Vector3.UnitZ;
    }

    public readonly float Fraction => MaxShield > 1e-4f ? Math.Clamp(CurrentShield / MaxShield, 0f, 1f) : 0f;
}
