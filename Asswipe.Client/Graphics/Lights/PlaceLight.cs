using System.Numerics;

namespace Asswipe.Client.Graphics.Lights;

/// <summary>One lamp or sun around a place: where it is from there, which way it shines, its color with its strength, and its cone.</summary>
public readonly record struct FarLight(Vector3 Place, float Kind, Vector3 Direction, float Range, Vector3 Color, float Inner, float Outer);

/// <summary>What lights a place that the camera isn't at, such as the other side of a wormhole.</summary>
/// <param name="Ambient">From all sides.</param>
/// <param name="SkyUp">The sky straight up, at the horizon and below it.</param>
/// <param name="SkyAxis">Local radial up direction for the sky gradient (planet normal at the mouth, or +Y in space).</param>
public readonly record struct PlaceLight(IReadOnlyList<FarLight> Lights, Vector3 Ambient, Vector3 SkyUp, Vector3 SkyLevel, Vector3 SkyDown, Vector3 SkyAxis);
