using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.AI;

/// <summary>What a brain does in a bind and a grapple (CloseQuartersAiSystem). Every value is a chance per thought.</summary>
[NotReplicated]
public struct CloseQuartersAiComponent : IComponent
{
    /// <summary>Seconds between thoughts.</summary>
    public float ThinkTime = 0.4f;
    /// <summary>In a bind: push, wind, strike with a free limb, grab. Whatever is left it waits.</summary>
    public float Push = 0.3f, Wind = 0.2f, Strike = 0.25f, Grab = 0.1f;
    /// <summary>Leaves a bind once the opponent has this much of the control (of 1).</summary>
    public float LeaveAt = 0.5f;
    /// <summary>Breaks free when held.</summary>
    public float Struggle = 0.4f;
    /// <summary>Grabs an opponent this close (m) out of nothing.</summary>
    public float OpenGrab = 0.05f, OpenGrabDistance = 0.8f;

    [YamlIgnore] public float ThinkLeft;

    public CloseQuartersAiComponent() { }
}
