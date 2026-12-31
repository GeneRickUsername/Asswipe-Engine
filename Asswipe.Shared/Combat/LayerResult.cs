using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Shared.Combat;

/// <summary>What one hit did on its way through the layers of a body part.</summary>
public sealed class LayerResult(BodyPartPrototype part)
{
    public BodyPartPrototype Part { get; } = part;
    /// <summary>Harm to each layer.</summary>
    public readonly float[] Harm = new float[part.Layers.Count];
    /// <summary>Damage that got past each layer, for the organs behind it.</summary>
    public readonly float[] Past = new float[part.Layers.Count];
    /// <summary>Harm to what the layers hold.</summary>
    public float Inside;
    /// <summary>Layers this hit broke, a bit for each.</summary>
    public uint Broke;
    /// <summary>A bullet's speed (m/s) out of the other side. 0: it is still in there.</summary>
    public float ExitSpeed;

    /// <summary>Something hard in the body stopped it: from there on it only crushed.</summary>
    public bool Held;
    /// <summary>It went through the last of what held the arm or leg on.</summary>
    public bool Severed;
    /// <summary>Harm to layers that feel nothing.</summary>
    public float Numb;

    /// <summary>Share (0..1) of the harm that hurts and bleeds.</summary>
    public float Felt => Total is > 0f and var total ? Math.Clamp(1f - Numb / total, 0f, 1f) : 1f;

    /// <summary>All the harm to the body.</summary>
    public float Total
    {
        get
        {
            float sum = Inside;
            foreach (float harm in Harm) sum += harm;
            return sum;
        }
    }

    /// <summary>Damage that reaches an organ. One that no layer here holds is behind all of them.</summary>
    public float Reaching(string organ)
    {
        if (Past.Length == 0) return 0f;
        int behind = Past.Length - 1;
        for (int i = 0; i < Past.Length; i++)
            if (Part.Layers[i].Holds.Contains(organ)) { behind = i; break; }
        return Past[behind] * Part.InsideHarm;
    }

    public override string ToString() =>
        string.Join(", ", Part.Layers.Select((l, i) => $"{l.Material} {Harm[i]:0.0}{((Broke >> i & 1) != 0 ? " broken" : "")}")) + $", inside {Inside:0.0}{(Severed ? ", severed" : "")}";
}
