namespace Asswipe.Shared.Components.Hands;

/// <summary>
/// Where a body's hands take hold (<c>- type: HandSockets</c>): the skin of the palm, the pads of bent fingers, between finger and thumb. A
/// weapon socket that names one (<c>hand:</c>) is laid on it, so the grip is on the palm and not in the middle of the fist.
/// </summary>
public struct HandSocketsComponent : IComponent
{
    public List<HandSocket> Sockets;
    /// <summary>Poses the fingers close through when they are fitted to a weapon: open, then shut.</summary>
    public string OpenPose;
    public string FistPose;
    public List<FingerChain> Fingers;
    /// <summary>The fingers start to close when the hand is this near to where it takes hold (m).</summary>
    public float CloseWithin = 0.06f;
    /// <summary>How fast they go to a new grip (1/s).</summary>
    public float CloseSpeed = 18f;

    public HandSocketsComponent()
    {
        Sockets = new List<HandSocket>();
        OpenPose = FistPose = string.Empty;
        Fingers = new List<FingerChain>();
    }

    public readonly HandSocket? Find(string bone, string name)
    {
        foreach (var socket in Sockets ?? [])
            if (socket.Bone == bone && socket.Name == name) return socket;
        return null;
    }
}
