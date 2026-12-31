using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Body;

/// <summary>What a body's eyes and ears let it see and hear.</summary>
public static class BodySenses
{
    /// <summary>How far (m) from the middle an organ has to be to be on a side. One nearer is for both.</summary>
    private const float Middle = 0.005f;

    /// <summary>Working right eye for a sighted pose, falling back to the left.</summary>
    public static bool TrySightEye(Entity body, out OrganComponent selected)
    {
        selected = default;
        bool found = false;
        foreach (var part in BodyFluidSystem.Organs(body))
        {
            if (!SkeletonHierarchy.IsAlive(part) || !part.Has<OrganComponent>()) continue;
            ref readonly var eye = ref part.Get<OrganComponent>();
            if (eye.Kind != OrganKind.Eye || eye.Function <= 0f ||
                !SkeletonHierarchy.BoneMap(body).TryGetValue(eye.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            selected = eye;
            if (eye.Offset.X < -Middle) return true;
            found = true;
        }
        return found;
    }

    /// <summary>
    /// How well a body's eyes or ears work on each side. A body that never had any does without them, and one that only ever had
    /// them on one side has that for both.
    /// </summary>
    /// <param name="fullAt">One that works this well is as good as a whole one.</param>
    public static Senses Of(Entity body, OrganKind kind, float fullAt)
    {
        float shock = SkeletonHierarchy.IsAlive(body) && body.Has<NerveComponent>() ? body.Get<NerveComponent>().Shock : 0f;
        float left = -1f, right = -1f;
        foreach (var organ in BodyFluidSystem.Organs(body))
        {
            if (!SkeletonHierarchy.IsAlive(organ) || !organ.Has<OrganComponent>()) continue;
            var o = organ.Get<OrganComponent>();
            if (o.Kind != kind) continue;
            float works = Math.Clamp(o.Efficiency(shock) / MathF.Max(fullAt, 1e-3f), 0f, 1f);
            // +X is the body's left.
            if (o.Offset.X > -Middle) left = MathF.Max(left, works);
            if (o.Offset.X < Middle) right = MathF.Max(right, works);
        }
        if (left < 0f && right < 0f) return Senses.Whole;
        return new Senses(left < 0f ? right : left, right < 0f ? left : right);
    }
}
