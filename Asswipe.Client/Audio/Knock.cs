using Asswipe.Shared.Prototypes.Audio;
using Silk.NET.Maths;

namespace Asswipe.Client.Audio;

/// <summary>One thing hitting another, about to be heard.</summary>
/// <param name="Thing">What the one that moved is made of.</param>
/// <param name="Against">What the other is made of.</param>
public readonly record struct Knock(Vector3D<double> Point, float Volume, float Pitch, AcousticMaterialPrototype Thing, AcousticMaterialPrototype Against);
