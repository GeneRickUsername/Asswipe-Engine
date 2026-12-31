using Arch.Core.Extensions;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Data.Movement;

namespace Asswipe.Shared.Components.Body;

/// <summary>On a body that stands on something other than two feet (<c>- type: Legs</c>): every leg it has.</summary>
public struct LegsComponent : IComponent
{
    public List<Leg> Legs = new();

    public LegsComponent() { }

    /// <summary>The legs a body has, whole or not. Without this component, a person's two.</summary>
    public static IReadOnlyList<Leg> Of(Entity body) =>
        body.IsAlive() && body.Has<LegsComponent>() && body.Get<LegsComponent>().Legs is { Count: > 0 } own ? own : Leg.Person;

    /// <summary>What one leg can do (0..1), before pain.</summary>
    public static float Function(Entity body, Leg leg) =>
        leg.Limb is { } limb && body.IsAlive() && body.Has<LimbConditionComponent>() ? body.Get<LimbConditionComponent>().Function(limb) : 1f;

    /// <summary>The legs it can put weight on: there, joined, and with power when they are machines.</summary>
    public static List<Leg> Standing(Entity body) => Of(body).Where(l => Function(body, l) > 0f).ToList();

    /// <summary>What the legs together can stand on (0..1), before pain.</summary>
    public static float Strength(Entity body) => StandingBalance.Strength(Of(body).Select(l => Function(body, l)).ToList());

    /// <summary>How unevenly the legs work: 0 even, 1 when half of them do nothing.</summary>
    public static float Limp(Entity body)
    {
        var works = Of(body).Select(l => Function(body, l)).ToList();
        float least = body.IsAlive() && body.Has<LimbConditionComponent>() ? body.Get<LimbConditionComponent>().MinFunction : 0f;
        return works.Count < 2 ? 0f : MathF.Min(1f, (works.Max() - works.Min()) / MathF.Max(0.01f, 1f - least) * 2f / works.Count);
    }
}
