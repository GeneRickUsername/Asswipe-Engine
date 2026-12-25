using Asswipe.Shared.Systems.Movement;
using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Roll;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Roll;

public sealed class ContestNumberSystem : EntitySystem
{
    [Dependency] private DamageNumberSystem _numbers = default!;

    [Event]
    public void OnContestRoll(ref ContestRollEvent ev)
    {
        if (!_numbers.Enabled || !SkeletonHierarchy.IsAlive(ev.First) || !ContestPoint(ev.First, ev.Second, out var point)) return;
        if (ev.HideFromDefender && SkeletonHierarchy.IsAlive(ev.Second) && ConditionTagSystem.IsLocalPlayer(ev.Second)) return;
        _numbers.Enqueue(new DamageNumberSystem.Number
        {
            Target = ev.First, Other = ev.Second, Point = point, Contest = ev.Kind,
            FirstValue = ev.FirstValue, SecondValue = ev.SecondValue, HideSecond = ev.HideSecond,
        });
    }

    /// <summary>Over the head, or halfway between the two heads.</summary>
    public static bool ContestPoint(Entity first, Entity second, out Vector3D<double> point)
    {
        point = default;
        if (!first.Has<TransformComponent>()) return false;
        const float head = 2.1f;
        point = CombatMovementSystem.Above(first, head);
        if (second != Entity.Null && SkeletonHierarchy.IsAlive(second) && second.Has<TransformComponent>())
            point = (point + CombatMovementSystem.Above(second, head)) * 0.5;
        return true;
    }

    public static string ContestText(DamageNumberSystem.Number n) =>
        MathF.Round(n.FirstValue).ToString("0", CultureInfo.InvariantCulture) + " vs " + (n.HideSecond ? "??" : MathF.Round(n.SecondValue).ToString("0", CultureInfo.InvariantCulture));

    /// <summary>Dark green for an attribute contest, dark blue for a skill contest.</summary>
    public static (Vector4 Badge, Vector4 Ink) ContestColors(ContestKind kind) => kind == ContestKind.Skill
        ? (new Vector4(0.05f, 0.14f, 0.45f, 0.92f), new Vector4(0.86f, 0.92f, 1f, 1f))
        : (new Vector4(0.04f, 0.32f, 0.1f, 0.92f), new Vector4(0.88f, 1f, 0.9f, 1f));
}
