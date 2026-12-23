using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Body;

/// <summary>Arms that are missing, someone else's or a machine: what they can still do, and the power they use.</summary>
public sealed class ArmSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -61; // before what reads the limbs

    private static readonly QueryDescription Armed = new QueryDescription().WithAll<ArmsComponent, LimbConditionComponent>();
    private static readonly QueryDescription Organs = new QueryDescription().WithAll<OrganComponent>();

    /// <summary>The arm at a shoulder, if it is not simply the one that grew there.</summary>
    public static Arm? Of(Entity body, Limb limb) => SkeletonHierarchy.IsAlive(body) && body.Has<ArmsComponent>() ? body.Get<ArmsComponent>().Of(limb) : null;

    public static ArmState StateOf(Entity body, Limb limb) => Of(body, limb)?.State ?? ArmState.On;

    /// <summary>Nothing is there at this bone.</summary>
    public static bool Gone(Entity body, string bone) => LimbConditionComponent.LimbOf(bone) is { } limb && StateOf(body, limb) == ArmState.Gone;

    /// <summary>The same as <see cref="Of"/>, for changing it.</summary>
    public Arm? Open(Entity body, Limb limb)
    {
        if (limb is not (Limb.ArmL or Limb.ArmR)) return null;
        if (!body.Has<ArmsComponent>()) AddComponent(body, new ArmsComponent());
        return body.Get<ArmsComponent>().Of(limb);
    }

    /// <summary>A blow on something that isn't flesh. Returns what is left of it for the body.</summary>
    public static float Absorb(Entity body, string bone, float damage)
    {
        if (LimbConditionComponent.LimbOf(bone) is not { } limb || Of(body, limb) is not { Flesh: false } arm) return damage;
        if (arm.State != ArmState.Gone) arm.Part.Health = MathF.Max(0f, arm.Part.Health - damage);
        return 0f;
    }

    public override void Update(float deltaTime)
    {
        Core.World.Query(in Armed, (ref ArmsComponent arms, ref LimbConditionComponent state) =>
        {
            Drain(ref arms.Left.Part, arms.Left.State, deltaTime);
            Drain(ref arms.Right.Part, arms.Right.State, deltaTime);
            (state.WorksL, state.WorksR) = (arms.Left.Works, arms.Right.Works);
        });
        Core.World.Query(in Organs, (ref OrganComponent organ) =>
        {
            if (organ.Machine && !organ.Loose && organ.Charge > 0f) organ.Charge = MathF.Max(0f, organ.Charge - deltaTime);
        });
    }

    private static void Drain(ref BodyPartComponent part, ArmState state, float seconds)
    {
        if (part.Machine && state == ArmState.On) part.Charge = MathF.Max(0f, part.Charge - seconds);
    }

    /// <summary>Two arms of flesh again.</summary>
    public void Restore(Entity body)
    {
        if (body.Has<ArmsComponent>()) RemoveComponent<ArmsComponent>(body);
        if (!body.Has<LimbConditionComponent>()) return;
        ref var state = ref body.Get<LimbConditionComponent>();
        state.WorksL = state.WorksR = 1f;
    }
}
