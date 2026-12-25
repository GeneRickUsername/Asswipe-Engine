using Asswipe.Client.Audio.Acoustics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Audio;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Ocean;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Audio;

/// <summary>Knows whether the listener and each sound are under water, and so what the sea does to that sound.</summary>
public sealed class SoundWaterSystem : EntitySystem
{
    [Dependency] private SeaSystem _sea = default!;
    [Dependency] private RoomAirSystem _rooms = default!;
    [Dependency] private AcousticSurfaceSystem _scene = default!;

    /// <summary>How much of the listener is under water (0..1).</summary>
    public float Ear { get; private set; }

    /// <summary>SoundSystem says where the listener is before it places the sounds.</summary>
    public void Listen(in Vector3D<double> at) => Ear = Under(at);

    /// <summary>How much of a point is under water (0..1). It is soft at the surface, so that nothing clicks when waves go over it.
    /// Aboard something the sea is that around it, and only a closed room keeps it out.</summary>
    public float Under(in Vector3D<double> at) =>
        _sea.Any && _sea.SeenFrom(at, true) is { } sea && sea.Over < Edge && _rooms.ZoneAt(at) == null ? Math.Clamp(0.5f - sea.Over / (2f * Edge), 0f, 1f) : 0f;

    private float Edge => MathF.Max(_scene.Settings.SurfaceEdge, 1e-3f);

    public SoundMedium To(in Vector3D<double> source) => SoundMedium.Between(_scene.Settings, Ear, Under(source));

    /// <summary>How far a sound is heard from there (m).</summary>
    public float Range(SoundPrototype sound, in Vector3D<double> source) => Range(sound, Ear <= 0f ? 0f : Ear * Under(source));
    public float Range(SoundPrototype sound, float shared) => sound.MaxDistance * float.Lerp(1f, _scene.Settings.WaterCarry, shared);
}
