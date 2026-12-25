using System.Numerics;
using Asswipe.Client.Components.UI;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.UI;

/// <summary>Where a <see cref="WorldPanelComponent"/> is in the picture, and which of its pixels the mouse is on.</summary>
public static class WorldPanels
{
    /// <summary>Panels farther away than this (m) are not drawn.</summary>
    public const double MostDistance = 40;

    public static bool Seen(in WorldPanelComponent panel, in Vector3D<double> eye)
    {
        var to = eye - panel.At.Center;
        return panel.Pixels.X > 0f && panel.Pixels.Y > 0f && to.Length < MostDistance && Vector3.Dot(to.ToFloat(), panel.At.Normal) > 0f;
    }

    /// <summary>Turns canvas pixels (x, y, 0, 1) into clip space.</summary>
    /// <param name="viewFromEye">View and projection for places measured from <paramref name="eye"/>.</param>
    public static Matrix4x4 Place(in WorldPanelComponent panel, in Vector3D<double> eye, in Matrix4x4 viewFromEye)
    {
        var frame = panel.At;
        var corner = (frame.Center - eye).ToFloat() - frame.Right * (panel.Size.X / 2f) + frame.Up * (panel.Size.Y / 2f);
        var right = frame.Right * (panel.Size.X / panel.Pixels.X);
        var down = -frame.Up * (panel.Size.Y / panel.Pixels.Y);
        var place = new Matrix4x4(
            right.X, right.Y, right.Z, 0f,
            down.X, down.Y, down.Z, 0f,
            frame.Normal.X, frame.Normal.Y, frame.Normal.Z, 0f,
            corner.X, corner.Y, corner.Z, 1f) * viewFromEye;
        if (!panel.InFront) return place;
        // As near as reversed depth goes, but not quite, so that rounding can't clip it.
        const float near = 0.999f;
        (place.M13, place.M23, place.M33, place.M43) = (place.M14 * near, place.M24 * near, place.M34 * near, place.M44 * near);
        return place;
    }

    /// <summary>The canvas pixel under a point of the picture, which may be off the canvas. Null where the panel's plane isn't in view.</summary>
    public static Vector2? PixelAt(in Matrix4x4 place, Vector2 mouse, Vector2 picture)
    {
        if (picture.X <= 0f || picture.Y <= 0f) return null;
        // Depth plays no part, so its row and column are left out.
        var flat = new Matrix4x4(
            place.M11, place.M12, 0f, place.M14,
            place.M21, place.M22, 0f, place.M24,
            0f, 0f, 1f, 0f,
            place.M41, place.M42, 0f, place.M44);
        if (!Matrix4x4.Invert(flat, out var back)) return null;
        var ndc = mouse / picture * 2f - Vector2.One;
        var at = Vector4.Transform(new Vector4(ndc, 0f, 1f), back);
        // What comes back is the pixel divided by its distance: behind the camera that is negative.
        return at.W > 0f && float.IsFinite(at.X / at.W) && float.IsFinite(at.Y / at.W) ? new Vector2(at.X, at.Y) / at.W : null;
    }

    /// <summary>The smallest canvas in the shape of <paramref name="size"/> that has room for <paramref name="needed"/> pixels.</summary>
    public static Vector2 Fit(Vector2 size, Vector2 needed)
    {
        float perMetre = MathF.Max(needed.X / size.X, needed.Y / size.Y);
        return size * perMetre;
    }
}
