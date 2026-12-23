using System.Numerics;

namespace Asswipe.Client.Systems.Spills;

/// <summary>A drop hit a surface on this screen.</summary>
public readonly record struct DropLandedEvent(Vector3 Point, Vector3 Normal, string Fluid, float Litres);
