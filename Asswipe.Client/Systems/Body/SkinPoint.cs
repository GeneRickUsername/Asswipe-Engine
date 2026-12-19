namespace Asswipe.Client.Systems.Body;

/// <summary>A point on a body's skin: a triangle of its mesh and barycentrics (of its second and third vertex).</summary>
public readonly record struct SkinPoint(uint Triangle, float B1, float B2);

