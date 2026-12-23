using System.Numerics;

namespace Asswipe.Shared.Data.Body;

/// <summary>What a deep wound that nobody closed well leaves.</summary>
/// <param name="Wound">The kind of wound it was.</param>
/// <param name="Local">Where it is in its bone's frame.</param>
public readonly record struct Scar(string Wound, string Bone, Vector3 Local);
