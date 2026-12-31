using System.Numerics;
using Asswipe.Shared.Components.Weapons;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// How a firearm works: its moving parts and the links between them. Nothing here is a pose or a key. The trigger lets the hammer
/// go, the hammer hits the round, the shot drives the action back, and the springs bring it home again (<c>MechanismSimulation</c>).
/// The names say which part a hand works for each handling step.
/// </summary>
public sealed class WeaponMechanism
{
    public List<MechanismPart> Parts = new();
    public List<MechanismLink> Links = new();

    /// <summary>The part the finger pulls.</summary>
    public string Trigger = string.Empty;
    /// <summary>The part the off hand pulls back at the ActionHandle socket (a slide, a charging handle); empty = none.</summary>
    public string Handle = string.Empty;
    /// <summary>The part that has to be home for the breech to count as closed; empty = always closed.</summary>
    public string Bolt = string.Empty;
    /// <summary>The part the thumb cocks.</summary>
    public string Hammer = string.Empty;
    /// <summary>The part that comes out with the magazine, or the crane that swings the cylinder out.</summary>
    public string Magazine = string.Empty;
    /// <summary>A revolver's cylinder, and the star that pushes its cases out.</summary>
    public string Cylinder = string.Empty;
    public string Ejector = string.Empty;
    /// <summary>The part that shows what the selector is on: home is safe, halfway semi, all the way auto.</summary>
    public string SelectorPart = string.Empty;

    /// <summary>Bone of the round in the chamber, which goes back with the bolt; a revolver has one for each chamber (<c>round.{0}</c>, from 0).
    /// A bone below it named the same plus <c>.bullet</c> is gone once it has fired.</summary>
    public string Round = string.Empty;
    /// <summary>Bone of the round on top of the magazine, gone when the magazine is empty.</summary>
    public string MagazineRound = string.Empty;

    /// <summary>The item a magazine is when it is out of the gun and in a hand (entity prototype); empty = magazines are only counted.</summary>
    public string MagazineItem = string.Empty;
    /// <summary>Where the off hand waits with a magazine, from where it has the magazine out of the gun (m, in the gun's frame).</summary>
    public Vector3 LoadFrom;

    /// <summary>What the selector goes through (a gun with none only has the weapon's manual safety).</summary>
    public List<AllowedFireModes> Selector = new();
    /// <summary>How far the press check opens the action (m).</summary>
    public float PressCheckTravel = 0.012f;
    /// <summary>How the gun gives way in the hand when one of its parts is pulled.</summary>
    public WeaponHold Hold = new();
    /// <summary>How far the gun leans over while the hands work it (degrees).</summary>
    public float HandlingCant = 15f;
    /// <summary>How fast a finger pulls and lets go of the trigger, and a thumb the hammer (m/s).</summary>
    public float FingerSpeed = 0.12f;
    /// <summary>Seconds of a click of the mouse the finger stays on the trigger at least.</summary>
    public float ShortestPull = 0.09f;
    /// <summary>Simulated time step (s).</summary>
    public float TimeStep = 0.00025f;
    /// <summary>Internal firing-pin block: when true, hammer strikes only ignite primers while the trigger is pulled.</summary>
    public bool DropSafe = true;
    /// <summary>Minimum bolt speed (m/s) crossing the eject port during automatic cycling to avoid a stovepipe jam.</summary>
    public float MinEjectSpeed = 0.85f;
    /// <summary>Number of barrels driven by the multi-barrel index splitter (1 = standard single barrel).</summary>
    public int BarrelCount = 1;
    /// <summary>Multi-barrel firing order: Single, Rotary (minigun), Alternating (twin-linked), or Volley (simultaneous).</summary>
    public MultiBarrelMode BarrelMode = MultiBarrelMode.Single;

    public int IndexOf(string part) => part.Length == 0 ? -1 : Parts.FindIndex(p => p.Name == part);
    public bool HasCylinder => Cylinder.Length > 0;
}

/// <summary>Multi-barrel firing progression for rotary, alternating, and volley weapons.</summary>
public enum MultiBarrelMode : byte
{
    Single = 0,
    Rotary,
    Alternating,
    Volley
}
