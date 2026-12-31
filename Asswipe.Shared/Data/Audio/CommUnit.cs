using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Audio;

/// <summary>A comm unit that is on.</summary>
/// <param name="Holder">The machine it is in, or who wears it.</param>
/// <param name="Worn">It sits in a suit or on a head: its wearer hears and is heard through it without any air.</param>
/// <param name="Hears">How far (m) it hears someone from.</param>
/// <param name="Carries">How far (m) what it says is heard.</param>
/// <param name="Star">Where it is. Empty when that is nowhere in particular, which every other place can reach.</param>
public readonly record struct CommUnit(Entity Holder, bool Worn, Vector3D<double> At, int Channel, float Hears, float Carries, string Star);
