using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Systems.Body;

/// <summary>Turns an organ in a body into a loose part and back. It keeps its health, and whatever else it is.</summary>
public static class OrganSwap
{
    /// <summary>Where a kind of organ goes as a loose part. Null: it can't be taken out.</summary>
    public static PartSlot? SlotOf(OrganKind kind) => kind switch
    {
        OrganKind.Heart => PartSlot.Heart,
        OrganKind.Lung => PartSlot.Lung,
        OrganKind.Liver => PartSlot.Liver,
        OrganKind.Stomach => PartSlot.Stomach,
        OrganKind.Eye => PartSlot.Eye,
        OrganKind.Ear => PartSlot.Ear,
        _ => null,
    };

    /// <summary>Leaves an empty place, and returns what was in it.</summary>
    public static BodyPartComponent TakeOut(Entity organ)
    {
        ref var o = ref organ.Get<OrganComponent>();
        var part = new BodyPartComponent
        {
            Slot = SlotOf(o.Kind) ?? default, Machine = o.Machine, Health = o.Health, MaxHealth = o.MaxHealth, Strength = o.Strength, Charge = o.Charge, MostCharge = o.MostCharge,
            Lung = organ.Has<LungComponent>() ? organ.Get<LungComponent>().Kind : string.Empty, Item = o.Item,
            Bleeds = o.BleedScale, Pain = o.PainScale, Oxygen = o.OxygenDemand, Shock = o.ShockSensitivity, Pressure = o.PressureSensitivity,
        };
        (o.Health, o.Out, o.Loose, o.LastCause) = (0f, true, false, "organ taken out");
        return part;
    }

    /// <summary>Puts a part in an empty place. It does nothing until it is joined.</summary>
    public static void PutIn(Entity organ, in BodyPartComponent part)
    {
        ref var o = ref organ.Get<OrganComponent>();
        (o.Out, o.Loose, o.Machine, o.Health, o.MaxHealth, o.Strength, o.Charge, o.MostCharge, o.Item) =
            (false, true, part.Machine, part.Health, part.MaxHealth, part.Strength, part.Charge, part.MostCharge, part.Item);
        (o.BleedScale, o.PainScale, o.OxygenDemand, o.ShockSensitivity, o.PressureSensitivity) = (part.Bleeds, part.Pain, part.Oxygen, part.Shock, part.Pressure);
        if (organ.Has<LungComponent>()) organ.Get<LungComponent>().Kind = part.Lung.Length > 0 ? part.Lung : LungPrototype.DefaultId;
    }
}
