using Silk.NET.Maths;
using System.Numerics;

namespace Asswipe.Client.Systems.Spills;

/// <summary>A drop hit a surface on this screen.</summary>
public readonly record struct DropLandedEvent(Vector3D<double> Point, Vector3 Normal, string Fluid, float Litres);
