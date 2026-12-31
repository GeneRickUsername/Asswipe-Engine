using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Body;

/// <summary>On an item: a limb or an organ that can be put into a body (<c>- type: BodyPart</c>), of flesh or a machine.</summary>
[NotReplicated]
public struct BodyPartComponent : IComponent
{
    public PartSlot Slot;
    /// <summary>It doesn't bleed, hurt or heal, and stops when it has no power.</summary>
    public bool Machine;
    public float Health = 60f, MaxHealth = 60f;
    /// <summary>How well it does its job when it is whole. Flesh is 1.</summary>
    public float Strength = 1f;
    /// <summary>Seconds of power left, and with a full battery.</summary>
    public float Charge, MostCharge;
    /// <summary>A lung: its <c>lung</c> prototype.</summary>
    public string Lung = string.Empty;
    /// <summary>What it becomes when it is taken out again. Empty: the usual item for flesh.</summary>
    public string Item = string.Empty;

    /// <summary>An organ of flesh: how it bleeds, hurts, breathes and bears pressure.</summary>
    public float Bleeds, Pain, Oxygen, Shock, Pressure;

    public BodyPartComponent() { }

    /// <summary>0 to <see cref="Strength"/>: how well it works now.</summary>
    public readonly float Works => Machine && Charge <= 0f ? 0f : Strength * (MaxHealth > 0f ? Math.Clamp(Health / MaxHealth, 0f, 1f) : 1f);
}
