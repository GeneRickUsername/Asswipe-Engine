namespace Asswipe.Shared.Combat;

/// <summary>How a bind ends once two weapons are locked.</summary>
public enum BindEnd : byte { Holding, Disarm }

/// <summary>
/// The pure rules of a clash and a bind from the combat design: whether crossed edges bind or bounce, how much force each
/// fighter puts in by where the contact sits on their weapon, how the contest turns the bind about its axle, and how far
/// a bounce throws the weapons. No world, no frame: the combat system feeds numbers in and reads the result.
/// </summary>
public static class BindRules
{
    /// <summary>
    /// Force a fighter can put into a bind: 1 with the contact at their hand, down to 0.3 at the tip. <paramref name="along"/>
    /// is the contact's place on their weapon (0 = hand, 1 = tip).
    /// </summary>
    public static float Leverage(float along) => 1f - 0.7f * Math.Clamp(along, 0f, 1f);

    /// <summary>The push: strength times leverage.</summary>
    public static float Push(float strength, float along) => strength * Leverage(along);

    /// <summary>
    /// Chance that crossed edges lock rather than bounce. A toss-up (0.5) leaning on timing (-1 the defender was late to
    /// +1 the defender was early), the defender's strength against the attacker's (ratio), and how near the hand the
    /// defender met the blow (a defender close to the hilt holds it). Kept between 0.1 and 0.9 so neither is certain.
    /// </summary>
    public static float BindChance(float timing, float strengthRatio, float defenderAlong)
    {
        float p = 0.5f + 0.2f * Math.Clamp(timing, -1f, 1f) + 0.15f * (Math.Clamp(strengthRatio, 0.25f, 4f) - 1f)
                  + 0.1f * (0.5f - Math.Clamp(defenderAlong, 0f, 1f));
        return Math.Clamp(p, 0.1f, 0.9f);
    }

    public static bool Binds(ref SharedRandom random, float timing, float strengthRatio, float defenderAlong) =>
        random.Value() < BindChance(timing, strengthRatio, defenderAlong);

    /// <summary>How far a weapon is thrown apart on a bounce (m): the blow's energy over the weapon's mass.</summary>
    public static float BounceDistance(float blowEnergy, float weaponMass) =>
        Math.Clamp(blowEnergy / Math.Max(0.2f, weaponMass), 0f, 3f);

    /// <summary>
    /// One step of the contest: the bind turns about the axle toward the weaker fighter by the push difference, in radians
    /// per second (one radian per second per unit of push difference) scaled by <paramref name="dt"/>. Positive favours the first fighter. A fighter not pressing (M1 up)
    /// puts in no push.
    /// </summary>
    public static float AxleStep(float pushA, bool pressingA, float pushB, bool pressingB, float dt)
    {
        float a = pressingA ? pushA : 0f, b = pressingB ? pushB : 0f;
        return (a - b) * dt;
    }

    /// <summary>The bind may turn this far (radians) either way before it reaches its limit.</summary>
    public const float AxleLimit = 0.6f;

    /// <summary>A bind that reaches its limit while the winner holds M1 ends in a disarm; otherwise it keeps holding.</summary>
    public static BindEnd EndOf(float axleAngle, bool winnerPressing) =>
        Math.Abs(axleAngle) >= AxleLimit && winnerPressing ? BindEnd.Disarm : BindEnd.Holding;

    /// <summary>Where the contact slides along a fighter's weapon when they step: in drives it toward their hand.</summary>
    public static float Slide(float along, float stepIn, float dt) => Math.Clamp(along - stepIn * 0.5f * dt, 0f, 1f);
}
