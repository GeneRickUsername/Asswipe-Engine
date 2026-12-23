using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>On a body whose arms are not all its own: what is at each shoulder. ArmSystem adds it when surgery starts on one.</summary>
[NotReplicated]
public struct ArmsComponent : IComponent
{
    [YamlIgnore] public Arm Left = new(), Right = new();

    public ArmsComponent() { }

    public readonly Arm? Of(Limb limb) => limb switch { Limb.ArmL => Left, Limb.ArmR => Right, _ => null };
}

/// <summary>One shoulder.</summary>
public sealed class Arm
{
    public ArmState State;
    /// <summary>The blood is held back, so it can be taken off.</summary>
    public bool Tied;
    /// <summary>Health, power and the like. Used for machines; the wounds say how hurt flesh is.</summary>
    public BodyPartComponent Part = new() { Slot = PartSlot.Arm };

    /// <summary>Of flesh, and there: it bleeds, hurts and heals.</summary>
    public bool Flesh => State != ArmState.Gone && !Part.Machine;
    /// <summary>What it can do, before its wounds.</summary>
    public float Works => State != ArmState.On ? 0f : Part.Machine ? Part.Works : 1f;
}
