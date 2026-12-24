using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Building;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Body;

/// <summary>Takes arms and legs off a body, by a saw or by a blow, and leaves them lying there.</summary>
public sealed class LimbLossSystem : EntitySystem
{
    [Dependency] private BuildStockSystem _stock = default!;
    [Dependency] private WoundSystem _wounds = default!;
    [Dependency] private LimbSystem _limbs = default!;

    /// <summary>
    /// The arm or leg comes off with its wounds. One of flesh that was cut leaves a stump, which bleeds unless it is tied off.
    /// </summary>
    /// <param name="cut">Where it was cut (bone frame). Null: it was taken off without a cut.</param>
    /// <param name="hurts">Damage of the stump.</param>
    public bool TakeOff(Entity body, Limb limb, (string Bone, Vector3 Local, Vector3 Outward)? cut, float hurts, Vector3D<double> at)
    {
        if (WoundWork.Of(body) is not { } list || _limbs.Open(body, limb) is not { State: not LimbState.Gone } socket) return false;
        var part = socket.Part;
        bool flesh = socket.Flesh;
        if (flesh) part.Health = MathF.Max(0f, part.MaxHealth - list.Damage(limb));
        RemoveWounds(body, limb);
        socket.State = LimbState.Gone;
        if (flesh && cut is { } c) _wounds.Make(body, "Stump", c.Bone, c.Local, c.Outward, hurts, socket.Tied ? 0.1f : 1f);
        socket.Tied = false;
        Drop(part, socket.Slot + "Part", at);
        return true;
    }

    /// <summary>A limb's wounds go with it, and stop bleeding.</summary>
    public static void RemoveWounds(Entity body, Limb limb)
    {
        if (WoundWork.Of(body) is not { } list) return;
        foreach (var w in list.All) if (w.Limb == limb) StopBleeding(body, w);
        list.Remove(limb);
    }

    public static void StopBleeding(Entity body, Wound wound)
    {
        if (wound.BleedId >= 0 && body.Has<CirculationComponent>() && body.Get<CirculationComponent>().Bleeds?.Find(b => b.Id == wound.BleedId) is { } bleed) bleed.Rate = 0f;
        wound.BleedId = -1;
    }

    /// <summary>Leaves a part lying somewhere, as its own item or as one of flesh.</summary>
    public void Drop(BodyPartComponent part, string flesh, Vector3D<double> at) =>
        _stock.Make(part.Item.Length > 0 ? part.Item : flesh, at, item =>
        {
            if (item.Has<BodyPartComponent>()) item.Set(part);
            else AddComponent(item, part);
        });

    /// <summary>A place on a body and the way out of it there, in the frame of a bone.</summary>
    public static (Vector3 Local, Vector3 Outward) LocalOf(Entity body, string bone, Vector3D<double> point, Vector3 normal)
    {
        if (!SkeletonHierarchy.BoneMap(body).TryGetValue(bone, out var b) || !Matrix4X4.Invert(b.Get<TransformComponent>().WorldMatrix, out var back)) return (Vector3.Zero, Vector3.UnitY);
        var outward = Vector3D.TransformNormal(new Vector3D<double>(normal.X, normal.Y, normal.Z), back).ToFloat();
        return (Vector3D.Transform(point, back).ToFloat(), outward.LengthSquared() > 1e-8f ? Vector3.Normalize(outward) : Vector3.UnitY);
    }
}
