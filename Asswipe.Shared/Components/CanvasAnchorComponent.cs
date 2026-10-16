using System.Numerics;

using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Graphics;

public enum AnchorPoint
{
    TopLeft,
    TopCenter,
    TopRight,
    CenterLeft,
    Center,
    CenterRight,
    BottomLeft,
    BottomCenter,
    BottomRight,
    Custom
}

public struct CanvasAnchorComponent : IComponent
{
    /// <summary>
    /// Screen position in normalized coordinates: (0,0) = Top-Left, (1,1) = Bottom-Right.
    /// Used if AnchorPoint is set to Custom.
    /// </summary>
    public Vector2 ScreenPosition;

    /// <summary>
    /// Preset anchor point on screen. Overrides ScreenPosition unless set to Custom.
    /// </summary>
    public AnchorPoint Anchor;

    /// <summary>
    /// Additional pixel or unit offset on screen plane (X = right, Y = down).
    /// </summary>
    public Vector2 PixelOffset;

    /// <summary>
    /// Distance in world units in front of the camera (near plane offset).
    /// Must be greater than the camera's NearPlane distance.
    /// </summary>
    public float DistanceFromCamera;

    /// <summary>
    /// Scale multiplier for UI size compensation.
    /// </summary>
    public Vector3 Scale;

    /// <summary>
    /// If true, automatically orient the text facing towards the camera.
    /// </summary>
    public bool FaceCamera;

    public CanvasAnchorComponent()
    {
        ScreenPosition = new Vector2(0.5f, 0.5f);
        Anchor = AnchorPoint.Center;
        PixelOffset = Vector2.Zero;
        DistanceFromCamera = 1.0f;
        Scale = Vector3.One;
        FaceCamera = true;
    }
}
