using System.Numerics;

namespace Asswipe.Shared.Data.Spills;

/// <summary>A tool drawn over a surface, in world coordinates. <paramref name="Starts"/>: it was just put down.</summary>
public readonly record struct CleaningStroke(Vector3 From, Vector3 To, Vector3 Normal, float Seconds, bool Starts);
