namespace Asswipe.Shared.Components;

/// <summary>
/// Very important, stick on objects 'attached' to planets to get a surface position.
/// </summary>
public struct SurfacePositionComponent : IComponent
{
    /// <summary>
    /// -90 to 90
    /// </summary>
    public double Latitude;
    
    /// <summary>
    /// -180 to 180
    /// </summary>
    public double Longitude;
    
    /// <summary>
    /// Height above surface
    /// </summary>
    public double Altitude;
}