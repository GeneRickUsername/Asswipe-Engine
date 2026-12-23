using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>On a body whose arms and legs are not all its own: what is at each shoulder and hip. LimbSystem adds it when surgery starts on one.</summary>
[NotReplicated]
public struct LimbsComponent : IComponent
{
    [YamlIgnore] public LimbSocket ArmL = new(PartSlot.Arm), ArmR = new(PartSlot.Arm), LegL = new(PartSlot.Leg), LegR = new(PartSlot.Leg);

    public LimbsComponent() { }

    public readonly LimbSocket Of(Limb limb) => limb switch { Limb.ArmL => ArmL, Limb.ArmR => ArmR, Limb.LegL => LegL, _ => LegR };
}

/// <summary>One shoulder or hip.</summary>
public sealed class LimbSocket(PartSlot slot)
{
    /// <summary>What goes in it.</summary>
    public readonly PartSlot Slot = slot;
    public LimbState State;
    /// <summary>The blood is held back, so it can be taken off.</summary>
    public bool Tied;
    /// <summary>Health, power and the like. Used for machines; the wounds say how hurt flesh is.</summary>
    public BodyPartComponent Part = new() { Slot = slot };

    /// <summary>Of flesh, and there: it bleeds, hurts and heals.</summary>
    public bool Flesh => State != LimbState.Gone && !Part.Machine;
    /// <summary>What it can do, before its wounds.</summary>
    public float Works => State != LimbState.On ? 0f : Part.Machine ? Part.Works : 1f;
}
