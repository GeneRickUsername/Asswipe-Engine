namespace Asswipe.Shared.Components.Movement;

/// <summary>
/// Stage 4 biomechanical jump lifecycle (Bobbert &amp; van Ingen Schenau 1988; Lees &amp; Graham-Smith 1994/2005):
/// ground-locked countermovement &amp; triple-extension takeoff -&gt; velocity-driven ascent/apex/descent -&gt; eccentric landing.
/// </summary>
public enum JumpPhase : byte
{
    None = 0,
    /// <summary>Ground-locked countermovement dip + proximal-to-distal triple extension (hip -&gt; knee -&gt; ankle) before liftoff.</summary>
    Takeoff = 1,
    /// <summary>Ballistic ascent (vUp &gt; 0): upward arm thrust + bilateral (vertical) or lead-knee drive (running long jump).</summary>
    Ascent = 2,
    /// <summary>Apex hang (|vUp| small): limbs transition smoothly from drive to landing preparation.</summary>
    Apex = 3,
    /// <summary>Descending toward ground (vUp &lt; 0): feet reach forward-down, forefoot pre-tensions for shock absorption.</summary>
    Descent = 4,
    /// <summary>Post-touchdown ground-locked eccentric shock absorption (ankle -&gt; knee -&gt; hip flexion).</summary>
    Landing = 5,
}
