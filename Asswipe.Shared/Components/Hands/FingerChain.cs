namespace Asswipe.Shared.Components.Hands;

/// <summary>One finger's bones from the knuckle out, for closing it on what the hand holds.</summary>
public sealed class FingerChain
{
    public string Hand = "hand.R";
    public List<string> Bones = new();
    /// <summary>Length of the last bone, to the fingertip (m).</summary>
    public float Tip = 0.03f;
    /// <summary>How thick the finger is from its bone to its pad (m).</summary>
    public float Radius = 0.008f;
    /// <summary>The finger that goes on the trigger.</summary>
    public bool Trigger;
}
