using Asswipe.Client.Services;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Body;
using Asswipe.Shared.Systems.Body;

namespace Asswipe.Client.Systems.Body;

/// <summary>A blow that goes all the way through an arm or leg takes it off. Only in single player, like surgery: a server doesn't know anyone's wounds yet.</summary>
public sealed class LimbSeverSystem : EntitySystem
{
    [Dependency] private LimbLossSystem _loss = default!;
    [Dependency] private SurgerySystem _surgery = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    [Event]
    public void OnSevered(Entity<LimbConditionComponent> body, ref LimbSeveredEvent ev)
    {
        if (_network.IsConnected) return;
        var (local, outward) = LimbLossSystem.LocalOf(body.Owner, ev.Bone, ev.Point, ev.Outward);
        _loss.TakeOff(body.Owner, ev.Limb, (ev.Bone, local, outward), _surgery.Rules.StumpHurts, ev.Point);
        WoundWork.Sync(body.Owner);
    }
}
