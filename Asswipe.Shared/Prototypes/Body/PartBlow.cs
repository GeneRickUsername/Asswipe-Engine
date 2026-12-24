using Asswipe.Shared.Combat;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>A blow that a bone strikes: a claw, a bite. The part reaches for the enemy with it.</summary>
public sealed class PartBlow
{
    public DamageType Type { get; set; } = DamageType.Blunt;
    public float Damage { get; set; } = 8f;
    /// <summary>What moves with it (kg), and how fast (m/s): how hard it pushes.</summary>
    public float Mass { get; set; } = 3f;
    public float Speed { get; set; } = 7f;
    /// <summary>0 blunt, 1 a razor.</summary>
    public float Sharpness { get; set; }
    /// <summary>How far around its path it still hits (m).</summary>
    public float Width { get; set; } = 0.08f;

    /// <summary>Seconds it draws back, goes out, and comes back.</summary>
    public float Windup { get; set; } = 0.35f;
    public float Out { get; set; } = 0.12f;
    public float Back { get; set; } = 0.35f;
    /// <summary>How far it draws back, as a share of its reach.</summary>
    public float DrawBack { get; set; } = 0.35f;
    /// <summary>How many bones before this one move along.</summary>
    public int Bones { get; set; } = 2;
}
