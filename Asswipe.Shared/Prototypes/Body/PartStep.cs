namespace Asswipe.Shared.Prototypes.Body;

/// <summary>How a leg walks, as shares of how long it is.</summary>
public sealed class PartStep
{
    public float Length { get; set; } = 0.55f;
    public float Height { get; set; } = 0.14f;
    /// <summary>How much lower the body stands than the leg could reach, so the knee has room to bend.</summary>
    public float Crouch { get; set; } = 0.06f;
}
