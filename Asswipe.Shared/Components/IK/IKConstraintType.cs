namespace Asswipe.Shared.Components.IK;

/// <summary>
/// Joint limit kinds for IK. <see cref="Hinge"/> and <see cref="Cone"/> are the original two; the anatomical kinds after
/// them are measured in the joint's <em>rest frame</em> (the bone's rest orientation under its current parent: +Y along the
/// bone, X and Z across it) with separate swing ranges about the bone's X and Z axes and a twist range about Y:
/// <list type="bullet">
/// <item><see cref="Pivot"/>: turns about its own long axis only (atlanto-axial C1-C2, radioulnar). Twist range; the
/// swing ranges default to zero, so the bone keeps its rest direction.</item>
/// <item><see cref="Saddle"/>: two perpendicular axes, each with its own range, no twist of its own (thumb CMC,
/// sternoclavicular). The two swings are clamped independently, so the reachable set is a rectangle.</item>
/// <item><see cref="Condyloid"/>: ellipsoid joint, flex/extend and side-to-side, no twist (wrist, knuckles,
/// atlanto-occipital). The reachable set is an ellipse (four quadrant radii).</item>
/// <item><see cref="Plane"/>: gliding joint with small ranges in every direction (vertebral facets, carpals): an ellipse
/// with small radii plus a small twist.</item>
/// <item><see cref="BallAndSocket"/>: wide swing in every direction plus twist (shoulder, hip): an ellipse with four
/// quadrant radii and a twist range.</item>
/// </list>
/// Twist ranges are enforced on the solved rotation of every bone inside a chain (the end bone's twist belongs to its
/// target rotation).
/// </summary>
public enum IKConstraintType
{
    None,
    Hinge, // Revolute joint (e.g., Knee / Elbow)
    Cone,  // Symmetric cone around the parent segment (legacy ball joint)
    Pivot,
    Saddle,
    Condyloid,
    Plane,
    BallAndSocket
}
