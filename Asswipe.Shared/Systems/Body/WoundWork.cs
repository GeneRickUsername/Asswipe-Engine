using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Body;

/// <summary>Hurting and healing limbs through their wounds. A body without a list of wounds takes plain damage.</summary>
public static class WoundWork
{
    private static readonly Limb[] Limbs = Enum.GetValues<Limb>();

    public static WoundList? Of(Entity body) =>
        SkeletonHierarchy.IsAlive(body) && body.Has<WoundsComponent>() ? body.Get<WoundsComponent>().List : null;

    /// <summary>Harm that goes on, like a burn or thin air.</summary>
    public static void Hurt(Entity body, string wound, Limb limb, float damage, string? bone = null)
    {
        if (damage <= 0f || !SkeletonHierarchy.IsAlive(body) || !body.Has<LimbConditionComponent>() || LimbSystem.Of(body, limb) is { Flesh: false }) return;
        if (Of(body) is { } list && list.Type(wound) is { } type)
        {
            list.Worsen(type, bone ?? LimbConditionComponent.BoneOf(limb), limb, damage);
            Sync(body);
        }
        else body.Get<LimbConditionComponent>().Hurt(limb, damage);
    }

    /// <summary>Whether food can do anything for a limb.</summary>
    public static bool CanHeal(Entity body, Limb limb) =>
        Of(body) is { } list ? list.CanFeed(limb) : body.Has<LimbConditionComponent>() && body.Get<LimbConditionComponent>().Damage(limb) > 0f;

    /// <summary>Takes up to so much damage off a limb. Returns how much.</summary>
    public static float Heal(Entity body, Limb limb, float points)
    {
        if (!body.Has<LimbConditionComponent>()) return 0f;
        if (Of(body) is { } list)
        {
            float fed = list.Feed(limb, points);
            Sync(body);
            return fed;
        }
        ref var state = ref body.Get<LimbConditionComponent>();
        float healed = MathF.Min(state.Damage(limb), points);
        state.Hurt(limb, -healed);
        return healed;
    }

    /// <summary>Makes each limb as hurt as its wounds.</summary>
    public static void Sync(Entity body)
    {
        if (Of(body) is not { } list || !body.Has<LimbConditionComponent>()) return;
        ref var state = ref body.Get<LimbConditionComponent>();
        foreach (var limb in Limbs) state.Hurt(limb, list.Damage(limb) - state.Damage(limb));
        if (!body.Has<BodyLayersComponent>() || list.Materials is not { } materials) return;
        state.Layered = true;
        state.Lost = new Vector4(list.Lost(Limb.ArmL, state.MaxDamage, materials), list.Lost(Limb.ArmR, state.MaxDamage, materials),
            list.Lost(Limb.LegL, state.MaxDamage, materials), list.Lost(Limb.LegR, state.MaxDamage, materials));
    }

    public static void Clear(Entity body)
    {
        Of(body)?.Clear();
        Sync(body);
    }
}
