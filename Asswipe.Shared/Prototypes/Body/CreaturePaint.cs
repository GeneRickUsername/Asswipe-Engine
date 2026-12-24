using System.Numerics;

namespace Asswipe.Shared.Prototypes.Body;

public enum PaintPattern
{
    None,
    /// <summary>Bands around the part.</summary>
    Bands,
    /// <summary>Lines from its root to its end.</summary>
    Lines,
    Spots,
}

/// <summary>What color the skin of a body part is, and the pattern on it. Pores, dirt and blood stay on top.</summary>
public sealed class CreaturePaint
{
    /// <summary>Linear RGB, 0..1.</summary>
    public Vector3 Color { get; set; } = new(0.55f, 0.47f, 0.32f);
    public PaintPattern Pattern { get; set; }
    public Vector3 PatternColor { get; set; } = new(0.12f, 0.08f, 0.05f);
    /// <summary>From one band, line or spot to the next (m).</summary>
    public float PatternSize { get; set; } = 0.08f;
}
