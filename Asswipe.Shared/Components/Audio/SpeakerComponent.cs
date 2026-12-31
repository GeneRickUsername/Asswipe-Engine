namespace Asswipe.Shared.Components.Audio;

/// <summary>
/// What someone says in voice chat comes out here. A character's camera gets one when its rig is built (CharacterRigSystem),
/// and moving a voice elsewhere means putting this on something else.
/// </summary>
public struct SpeakerComponent : IComponent
{
    /// <summary>The body whose player is heard.</summary>
    public Entity Voice;
}
