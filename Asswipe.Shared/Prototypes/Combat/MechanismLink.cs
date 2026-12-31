using Asswipe.Shared.Components.Weapons;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>One relation between two parts of a weapon's action (see <see cref="MechanismLinkKind"/>). Distances are the parts' own travel (m).</summary>
public sealed class MechanismLink
{
    public MechanismLinkKind Kind = MechanismLinkKind.Catch;
    /// <summary>The part it acts on.</summary>
    public string Part = string.Empty;
    /// <summary>The other part, where the kind has one.</summary>
    public string By = string.Empty;
    public float At;
    public float Release;
    /// <summary>Catch: lets go while <see cref="By"/> is under <see cref="Release"/> rather than over it.</summary>
    public bool Below;
    /// <summary>Catch: this part going back past <see cref="CutAt"/> takes the trigger off the sear until the trigger is let out (a disconnector).</summary>
    public string Cut = string.Empty;
    public float CutAt;
    /// <summary>Works only with this part home (a bolt that has to be closed, a crane that has to be shut).</summary>
    public string Needs = string.Empty;
    /// <summary>Fire modes it works in; none = all.</summary>
    public AllowedFireModes Modes;
    /// <summary>Push/Pull/ShiftY: metres the other part goes for each metre of this one.</summary>
    public float Ratio = 1f;
    /// <summary>2D clearance threshold (m): when &gt; 0, this relation disengages whenever either part's 2nd axis (<c>Y</c>) slides out of the way (&gt;= ClearY).</summary>
    public float ClearY;
    /// <summary>Strike: slowest hit that sets off a primer (m/s).</summary>
    public float Speed = 1f;
    /// <summary>Drive.</summary>
    public float Impulse;
    public float Delay;
    public float Seconds = 0.001f;
}
