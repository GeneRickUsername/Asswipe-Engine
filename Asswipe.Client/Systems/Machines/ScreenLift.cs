using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Machines;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Machines;

/// <summary>Where the picture of a screen goes when it comes out of the glass.</summary>
public static class ScreenLift
{
    /// <summary>
    /// A place just over the glass that faces the camera, as far away as the glass is, so that it takes up the same part of
    /// the picture whatever the distance. It stays inside the picture.
    /// </summary>
    public static (BoardFrame At, Vector2 Size) Place(BoardFrame glass, Vector2 size, in ScreenLiftComponent how, Vector3D<double> eye,
        Vector3 forward, Vector3 right, Vector3 up, float fovY, float aspect)
    {
        var to = (glass.Center - eye).ToFloat();
        float away = MathF.Max(Vector3.Dot(to, forward), 0.1f);
        // Half of what the camera sees at that distance.
        var half = new Vector2(aspect, 1f) * (away * MathF.Tan(fovY / 2f));
        float scale = MathF.Min(half.Y * 2f * how.MostHeight / size.Y, half.X * 2f * how.MostWidth / size.X);
        var big = size * scale;
        var at = new Vector2(Vector3.Dot(to, right), Vector3.Dot(to, up) + big.Y / 2f + half.Y * 2f * how.Gap);
        var room = Vector2.Max(half - big / 2f, Vector2.Zero);
        at = Vector2.Clamp(at, -room, room);
        return (new BoardFrame(eye + (forward * away + right * at.X + up * at.Y).ToDouble(), right, up, -forward), big);
    }
}
