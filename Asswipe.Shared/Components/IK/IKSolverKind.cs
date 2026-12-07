namespace Asswipe.Shared.Components.IK;

public enum IKSolverKind
{
    /// <summary>Closed-form two-bone for 3-joint chains (legs, arms), FABRIK for anything longer.</summary>
    Auto,
    Fabrik,
    TwoBone
}
