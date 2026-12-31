using Arch.Core.Extensions;
using Asswipe.Shared.Components.Hands;

namespace Asswipe.Shared.Components.Items;

/// <summary>Something to lean on (<c>- type: Crutch</c>). Held in a hand, it takes part of the weight off a bad or missing leg.</summary>
public struct CrutchComponent : IComponent
{
    /// <summary>The share (0..1) of what the legs lack that it makes up for.</summary>
    public float Takes = 0.6f;
    /// <summary>How far (m) out to the side of the body it stands.</summary>
    public float Side = 0.35f;

    public CrutchComponent() { }

    /// <summary>The crutches in a body's hands, and whether each is in the left one.</summary>
    public static IEnumerable<(CrutchComponent Crutch, bool Left)> Of(Entity body)
    {
        if (!body.IsAlive() || !body.Has<HandsComponent>() || body.Get<HandsComponent>().Hands is not { } hands) yield break;
        foreach (var hand in hands)
            if (hand.IsAlive() && hand.Has<HandComponent>() && hand.Get<HandComponent>() is var h && h.Held.IsAlive() && h.Held.Has<CrutchComponent>())
                yield return (h.Held.Get<CrutchComponent>(), h.Left);
    }

    /// <summary>What a body's best crutch makes up for (0..1). 0 without one.</summary>
    public static float Help(Entity body) => Of(body).Select(c => Math.Clamp(c.Crutch.Takes, 0f, 1f)).DefaultIfEmpty(0f).Max();
}
