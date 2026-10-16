using System.Numerics;

using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Graphics;

/// <summary>
/// Component attached to an entity representing the primary rendering camera.
/// </summary>
public struct CameraComponent : IComponent
{
    public float FieldOfView = 60.0f; // In degrees
    public float NearClip = 0.1f;
    public float FarClip = 100000.0f;
    public bool IsActive = true;

    public Matrix4x4 ViewMatrix = Matrix4x4.Identity;
    public Matrix4x4 ProjectionMatrix = Matrix4x4.Identity;

    public CameraComponent() { }
}
