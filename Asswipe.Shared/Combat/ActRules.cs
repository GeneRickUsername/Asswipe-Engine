using Asswipe.Engine;
using Asswipe.Shared.Events.Body;

namespace Asswipe.Shared.Combat;

public static class ActRules
{
    /// <summary>Raises <see cref="CanActEvent"/> on the body: false when something on it says no.</summary>
    public static bool CanAct(Entity body, ActKind kind = ActKind.Any)
    {
        var ev = new CanActEvent(kind);
        EventBus.Raise(body, ref ev);
        return !ev.Cancelled;
    }
}
