namespace Asswipe.Shared.Components.Audio;

/// <summary>
/// Hears voices and says them again at every other unit on its channel (<c>- type: CommUnit</c>). Fitted in a machine, the level
/// of its net is its channel, and 0 is off. On something worn, the wearer picks the channel, and only they are heard through
/// it when there is no air.
/// </summary>
public struct CommUnitComponent : IComponent
{
    /// <summary>0 is off.</summary>
    public int Channel = 1;
    /// <summary>How far (m) it hears someone from, and how far what it says carries.</summary>
    public float Hears = 3f, Carries = 40f;

    public CommUnitComponent() { }
}
