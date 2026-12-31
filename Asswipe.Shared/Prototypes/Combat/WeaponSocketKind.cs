namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>A named anchor on the weapon: where a hand holds it, where a shot leaves, where a magazine seats, and so on.</summary>
public enum WeaponSocketKind : byte
{
    Custom = 0,
    /// <summary>The firing hand holds the weapon here (the weapon is placed so this socket sits in that hand).</summary>
    Grip,
    /// <summary>Where the off hand rests while just holding (foregrip, bow riser, shield strap).</summary>
    SupportHand,
    /// <summary>Shots leave here, along the socket's +Z.</summary>
    Muzzle,
    /// <summary>The magazine well (reloads bring the magazine here).</summary>
    Magazine,
    /// <summary>Spent cases and racked-out rounds leave here.</summary>
    EjectionPort,
    /// <summary>The line of sight for aiming down sights: the rear sight. Without a FrontSight socket it is this one's +Z.</summary>
    Sight,
    /// <summary>Thrown weapons leave the hand here.</summary>
    ThrowRelease,
    /// <summary>Where the off hand works the action (slide serrations, bolt handle, pump).</summary>
    ActionHandle,
    /// <summary>Optics, lights, bayonets: overrides an attachment's location.</summary>
    Attachment,
    /// <summary>The cutting / striking edge (melee hit sweeps run along it).</summary>
    Edge,
    // 11 was the retired stock socket.
    /// <summary>Where the off hand takes hold of the magazine, or works a revolver's cylinder.</summary>
    MagazineGrip = 12,
    /// <summary>The face of the trigger: the index finger's tip goes here.</summary>
    Trigger,
    /// <summary>Where an arrow's end sits on the string, and the drawing hand holds it.</summary>
    Nock,
    /// <summary>The tip of the front sight. With it, the line of sight goes from the Sight socket over this.</summary>
    FrontSight,
    /// <summary>Vehicle turret trunnion / pintle cradle socket where heavy weapons (tank guns, autocannons) mate to a turret mount.</summary>
    Mount,
    /// <summary>Front sling swivel near the muzzle / front sight base / handguard where a 2-point strap attaches.</summary>
    SlingFront,
    /// <summary>Rear sling swivel near the buttstock toe / rear receiver where a 2-point strap attaches.</summary>
    SlingRear,
}

