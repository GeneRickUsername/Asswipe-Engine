using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Body;

/// <summary>Arms and legs that are missing, someone else's or a machine: what they can still do, and the power they use.</summary>
public sealed class LimbSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -61; // before what reads the limbs

    private static readonly QueryDescription Joined = new QueryDescription().WithAll<LimbsComponent, LimbConditionComponent>();
    private static readonly QueryDescription Organs = new QueryDescription().WithAll<OrganComponent>();

    /// <summary>What is at a shoulder or hip, if it is not simply the limb that grew there.</summary>
    public static LimbSocket? Of(Entity body, Limb limb) => SkeletonHierarchy.IsAlive(body) && body.Has<LimbsComponent>() ? body.Get<LimbsComponent>().Of(limb) : null;

    public static LimbState StateOf(Entity body, Limb limb) => Of(body, limb)?.State ?? LimbState.On;

    /// <summary>Nothing is there at this bone.</summary>
    public static bool Gone(Entity body, string bone) => LimbConditionComponent.LimbOf(bone) is { } limb && StateOf(body, limb) == LimbState.Gone;

    /// <summary>The same as <see cref="Of"/>, for changing it.</summary>
    public LimbSocket Open(Entity body, Limb limb)
    {
        if (!body.Has<LimbsComponent>()) AddComponent(body, new LimbsComponent());
        return body.Get<LimbsComponent>().Of(limb);
    }

    /// <summary>A blow on something that isn't flesh. Returns what is left of it for the body.</summary>
    public static float Absorb(Entity body, string bone, float damage)
    {
        if (LimbConditionComponent.LimbOf(bone) is not { } limb || Of(body, limb) is not { Flesh: false } socket) return damage;
        if (socket.State != LimbState.Gone) socket.Part.Health = MathF.Max(0f, socket.Part.Health - damage);
        return 0f;
    }

    public override void Update(float deltaTime)
    {
        Core.World.Query(in Joined, (ref LimbsComponent limbs, ref LimbConditionComponent state) =>
        {
            foreach (var limb in Enum.GetValues<Limb>())
            {
                var socket = limbs.Of(limb);
                Drain(ref socket.Part, socket.State, deltaTime);
                state.Set(limb, socket.Works);
            }
        });
        Core.World.Query(in Organs, (ref OrganComponent organ) =>
        {
            if (organ.Machine && !organ.Loose && organ.Charge > 0f) organ.Charge = MathF.Max(0f, organ.Charge - deltaTime);
        });
    }

    private static void Drain(ref BodyPartComponent part, LimbState state, float seconds)
    {
        if (part.Machine && state == LimbState.On) part.Charge = MathF.Max(0f, part.Charge - seconds);
    }

    /// <summary>Arms and legs of flesh again.</summary>
    public void Restore(Entity body)
    {
        if (body.Has<LimbsComponent>()) RemoveComponent<LimbsComponent>(body);
        if (!body.Has<LimbConditionComponent>()) return;
        ref var state = ref body.Get<LimbConditionComponent>();
        foreach (var limb in Enum.GetValues<Limb>()) state.Set(limb, 1f);
    }
}
