namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>How firmly a gun sits in the hand while the other one pulls at its parts (<c>hold:</c> of a mechanism).</summary>
public sealed class WeaponHold
{
    /// <summary>The gun with the hand on it (kg), and how hard it is to turn about the grip (kg m²).</summary>
    public float Mass = 1.6f, Inertia = 0.012f;
    /// <summary>How hard the arm keeps it in place (N/m) and level (N m/radian).</summary>
    public float Stiffness = 3000f, TurnStiffness = 60f;
    /// <summary>1 comes back without swinging, less swings.</summary>
    public float Damping = 0.45f;
    /// <summary>How hard a hand pulls for each metre that it is past the end of a part's way (N/m), and at most (N).</summary>
    public float StopStiffness = 2000f, MostPull = 250f;
    /// <summary>The kick of a shot with one hand on the gun, against two, and what is left of it with the butt in the shoulder (a Shoulder socket).</summary>
    public float OneHandRecoil = 1.8f, ShoulderedRecoil = 0.65f;
    /// <summary>The off hand goes to the SupportHand socket by itself. Otherwise it is put there by hand, with the gun up to the eyes.</summary>
    public bool AutoSupport;
}
