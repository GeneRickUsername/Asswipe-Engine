using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.Weapons;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Body;

/// <summary>
/// Sends hits through the layers of a body (<see cref="LayerModel"/>). It only works out what happens: the harm lands with
/// the wound that WoundSystem makes of it, and a layer is as whole as its wounds leave it.
/// </summary>
public sealed class BodyLayerSystem : EntitySystem
{
    [Dependency] private BallisticPenetrationCalculatorSystem _ballistics = default!;

    private Func<string, LayerMaterialPrototype?>? _materials;
    private PenetrationMmSqFn? _penetration;

    private Func<string, LayerMaterialPrototype?> Materials => _materials ??= Proto.TryIndex<LayerMaterialPrototype>;

    private PenetrationMmSqFn Penetration => _penetration ??= _ballistics.ComputePenetrationMmSq;

    /// <summary>What a bone's part is built of, if the body has layers there.</summary>
    public BodyPartPrototype? PartOf(Entity body, string? bone)
    {
        if (string.IsNullOrEmpty(bone) || !SkeletonHierarchy.IsAlive(body) || !body.Has<BodyLayersComponent>()) return null;
        return body.Get<BodyLayersComponent>().Parts.TryGetValue(LimbConditionComponent.WithoutSide(bone), out var id) && id.IsValid
            ? Proto.TryIndex<BodyPartPrototype>(id.Id!) : null;
    }

    public LayerResult Blow(Entity body, string bone, BodyPartPrototype part, DamagePrototype kind, float damage, Vector3 side = default)
    {
        var dice = DiceOf(body, damage);
        var result = LayerModel.Blow(part, Worn(body, bone, part), kind, damage, ref dice, Materials, side);
        Keep(body, dice);
        return result;
    }

    public LayerResult Shot(Entity body, string bone, BodyPartPrototype part, in LayerShot shot, in LayerPath path)
    {
        var dice = DiceOf(body, shot.Speed);
        var result = LayerModel.Shot(part, Worn(body, bone, part), shot, path, ref dice, Materials, Penetration);
        Keep(body, dice);
        return result;
    }

    /// <summary>Whether a shot skips off the outside of a part, when that is hard. The slope is in <paramref name="obliquity"/> (degrees) then.</summary>
    public bool Skips(Entity body, string bone, BodyPartPrototype part, in DamageInput input, float speed, Vector3 side, ref float obliquity)
    {
        if (part.Layers.Count == 0 || part.Layers[0] is not { Material.IsValid: true } outer || Materials(outer.Material.Id!) is not { Hard: true } material || !outer.Covers(side)) return false;
        obliquity = MathF.Min(89f, obliquity + outer.AngleDegrees);
        float whole = outer.Integrity > 0f ? Math.Clamp(1f - Worn(body, bone, part)[0] / outer.Integrity, 0f, 1f) : 0f;
        return DamageModel.Skips(input.Type, input.Ammo, speed, obliquity, material, outer.Mm * whole, Penetration);
    }

    /// <summary>The harm each layer of a part has from its wounds.</summary>
    public static float[] Worn(Entity body, string bone, BodyPartPrototype part)
    {
        var worn = new float[part.Layers.Count];
        WoundWork.Of(body)?.AddHarm(bone, worn);
        return worn;
    }

    /// <summary>The body's own dice, which every machine rolls the same. A body without any gets them from the hit.</summary>
    public static SharedRandom DiceOf(Entity body, float hit)
    {
        uint seed = SharedRandom.Hash(BitConverter.SingleToUInt32Bits(hit), (uint)body.Id) | 1u;
        if (!SkeletonHierarchy.IsAlive(body) || !body.Has<NerveComponent>()) return new SharedRandom(seed);
        var dice = body.Get<NerveComponent>().Random;
        return dice.Seed == 0 ? new SharedRandom(seed) : dice;
    }

    public static void Keep(Entity body, SharedRandom dice)
    {
        if (SkeletonHierarchy.IsAlive(body) && body.Has<NerveComponent>()) body.Get<NerveComponent>().Random = dice;
    }
}
