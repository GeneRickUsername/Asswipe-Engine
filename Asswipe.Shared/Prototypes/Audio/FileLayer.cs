namespace Asswipe.Shared.Prototypes.Audio;

/// <summary>A recording: .wav or .ogg. One of <see cref="Files"/> is picked at random each time.</summary>
public sealed class FileLayer : SoundLayer
{
    /// <summary>Paths from the game folder, e.g. <c>Assets/Sounds/shot1.ogg</c>.</summary>
    public List<string> Files = new();
    public float Pitch = 1f;
}
