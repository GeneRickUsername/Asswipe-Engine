namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// The working bones of a bow. Pulling the string back (<see cref="WeaponFunction.DrawLength"/>) moves the nock bone, and the limbs
/// bend as far as they must for the string to stay as long as it is. The arrow hangs on the nock bone, so its end is on the string.
/// </summary>
public sealed class WeaponBow
{
    /// <summary>The bone in the middle of the string.</summary>
    public string Nock = string.Empty;
    /// <summary>The arrow's bone, below the nock; hidden with no arrow on the string.</summary>
    public string Arrow = string.Empty;
    public List<BowLimb> Limbs = new();
    /// <summary>How hard the string snaps back when it is let go (Hz), and how soon it is still.</summary>
    public float SnapFrequency = 14f;
    public float SnapDamping = 0.3f;
}
