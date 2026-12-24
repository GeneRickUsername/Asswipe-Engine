namespace Asswipe.Shared.Combat;

/// <summary>Which roll a <see cref="Asswipe.Shared.Events.Roll.RollEvent"/> is about.</summary>
public enum RollKind : byte
{
    Attack,
    Defense,
    /// <summary>The acting side of an opposed skill check.</summary>
    Skill,
    /// <summary>The side an opposed skill check is made against.</summary>
    SkillResist,
    /// <summary>A skill check against a target number (the difficulty is the modifier).</summary>
    SkillCheck,
    SkillImprove,
    AbilityContest,
    Pain,
    Oxygen,
    Fumble,
    /// <summary>Control of a bind.</summary>
    Bind,
    /// <summary>Taking hold of a body, or breaking free.</summary>
    Grapple,
}
