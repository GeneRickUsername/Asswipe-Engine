using System.Numerics;
using Asswipe.Client.Audio.Acoustics;
using Asswipe.Client.Graphics.Overlay;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Audio;

/// <summary>
/// Debug drawing of the sound rays (console: <c>overlay sound</c>): grey dots where the listener's rays bounced, and for each
/// playing sound a dot (green in the clear, red blocked), the way it bends round what is in its way, and its echoes.
/// </summary>
public sealed class SoundOverlay : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;

    private static readonly Vector4 BounceColor = new(0.7f, 0.7f, 0.7f, 0.5f), ClearColor = new(0.3f, 1f, 0.4f, 1f),
        BlockedColor = new(1f, 0.3f, 0.25f, 1f), EchoColor = new(1f, 0.8f, 0.2f, 1f);
    /// <summary>Echo gain drawn at full strength.</summary>
    private const float FullEcho = 0.2f;

    public void Draw(OverlayPen pen)
    {
        for (int ray = 0; ray < _sound.Fan.RayCount; ray++)
            foreach (ref readonly var bounce in _sound.Fan.BouncesOf(ray)) pen.Point(_sound.Origin + bounce.Position.ToDouble(), BounceColor, 3f);

        foreach (var sound in _sound.Active)
        {
            var at = sound.Position;
            var color = sound.Acoustics.Occluded ? BlockedColor : ClearColor;
            pen.Point(at, color, 10f);
            foreach (var path in sound.Acoustics.Paths)
            {
                if (path.Bounces == 0) continue;
                // Lines start at the first bounce: the listener is the camera itself.
                var line = path.Kind == AcousticPathKind.Echo ? EchoColor with { W = Math.Clamp(path.Gain.Y / FullEcho, 0.15f, 1f) } : color;
                var first = _sound.Origin + path.PointA.ToDouble();
                var last = path.Bounces > 1 ? _sound.Origin + path.PointB.ToDouble() : first;
                pen.Point(first, line, 7f);
                if (path.Bounces > 1) pen.Line(first, last, line, 1.5f);
                pen.Line(last, at, line, 1.5f);
            }
        }
    }
}
