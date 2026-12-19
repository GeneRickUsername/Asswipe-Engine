using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>How a firearm's action cycles (Receiver-style: every mechanism is its own step).</summary>
public enum FirearmActionType : byte { SemiAuto = 0, Revolver, BoltAction, PumpAction, LeverAction, BreakAction }

/// <summary>Where the rounds wait.</summary>
public enum FirearmFeedType : byte { DetachableMagazine = 0, InternalMagazine, Cylinder, SingleShot }

/// <summary>What the trigger has to do.</summary>
public enum FirearmTriggerType : byte { SingleAction = 0, DoubleAction, Striker }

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
    /// <summary>The line of sight for aiming down sights.</summary>
    Sight,
    /// <summary>Thrown weapons leave the hand here.</summary>
    ThrowRelease,
    /// <summary>Where the off hand works the action (slide serrations, bolt handle, pump).</summary>
    ActionHandle,
    /// <summary>Optics, lights, bayonets: overrides an attachment's location.</summary>
    Attachment,
    /// <summary>The cutting / striking edge (melee hit sweeps run along it).</summary>
    Edge,
}

/// <summary>What a part of the weapon model does in the action loop.</summary>
public enum WeaponPartRole : byte
{
    /// <summary>Fixed to the weapon.</summary>
    Frame = 0,
    /// <summary>Moves back along -Z with the action's Slide channel (slide, bolt, pump).</summary>
    Slide,
    /// <summary>Drops along -Y with the Magazine channel, hidden when the gun has no magazine in.</summary>
    Magazine,
    /// <summary>Tips back with the Hammer channel.</summary>
    Hammer,
    /// <summary>Bends with the Draw channel (bow limbs, string).</summary>
    String,
}

/// <summary>
/// One weapon's model, anchors and working parts (<c>- type: weaponDefinition</c>, Editor Selector > Weapon Editor). Its id
/// is the <see cref="CombatWeaponPrototype"/> it describes. The weapon's own frame: +Z out the muzzle, +Y up, +X right,
/// metres.
///
/// <list type="bullet">
/// <item><see cref="Function"/>: how the weapon works (firearm action/feed/trigger, capacity, recoil; bow draw; throw;
/// melee reach). FirearmSystem takes a firearm's capacity, chambering, cycle time, recoil and the length of each handling
/// step (from the actions bound to steps) from here.</item>
/// <item><see cref="Sockets"/>: anchors and override locations. In game the gun is placed so <c>Grip</c> sits at the
/// firing hand, the off hand goes to <c>SupportHand</c> (or wherever an action key sends it) and shots leave at
/// <c>Muzzle</c>.</item>
/// <item><see cref="Parts"/>: box parts that make up the model, each with a role in the action loop.</item>
/// <item><see cref="Actions"/>: firing, reloading, checking the chamber and any custom action, as keyed channels (slide,
/// hammer, cant, magazine drop, draw, off-hand target) plus events that run the weapon's mechanics.</item>
/// </list>
/// </summary>
public sealed class WeaponDefinitionPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Skeleton (entity prototype) the editor previews it on.</summary>
    public string Preview = "PlayerEntity";
    /// <summary>The firing hand's bone.</summary>
    public string HandBone = "hand.R";
    /// <summary>The off hand's bone.</summary>
    public string SupportBone = "hand.L";

    public WeaponFunction Function = new();
    /// <summary>
    /// The melee function (authored in the Weapon Editor's Melee tab): when set it is laid over the weapon's
    /// <c>MeleeWeapon</c> component data at load. A ranged weapon can have one too (a pistol whip, a bow bash).
    /// </summary>
    public WeaponMelee? Melee;
    /// <summary>Skeletal mesh of the weapon (a ranged weapon's moving parts are bones of it); empty = box parts and <see cref="Model"/>.</summary>
    public string Skeleton = string.Empty;
    public List<WeaponSocketDefinition> Sockets = new();
    /// <summary>
    /// What the weapon hits and parries with: points and edges/shafts between two sockets, each with its own radius and
    /// damage type (the sweep, the contact test, the guard and the overlay all read these).
    /// </summary>
    public List<WeaponHitShape> HitShapes = new();
    public List<WeaponPartDefinition> Parts = new();
    public List<WeaponActionDefinition> Actions = new();
    /// <summary>
    /// Segments along the weapon where blocks and parries physically land (the flat of a blade, a staff's haft, a shield's
    /// face): a guarded hit whose path crosses one is stopped there.
    /// </summary>
    public List<WeaponBlockRail> BlockRails = new();
    /// <summary>Holster slot (by name) the weapon prefers when stowed; empty = the first slot that takes it.</summary>
    public string Holster = string.Empty;
    /// <summary>
    /// Mesh file drawn for the weapon in game (in hand and stowed) in place of its box <see cref="Parts"/>, e.g.
    /// <c>Assets/Models/sword.obj</c>; empty = the parts are drawn. The parts stay what the Weapon Editor shows and edits.
    /// </summary>
    public string Model = string.Empty;
    /// <summary>Where the model's origin sits in the weapon's frame (m).</summary>
    public Vector3 ModelPosition;
    /// <summary>Turns the model's own axes into the weapon's frame (+Z out of the muzzle or along the blade, +Y up).</summary>
    public Quaternion ModelRotation = Quaternion.Identity;
    /// <summary>Scale of the model (per axis, applied before <see cref="ModelRotation"/>).</summary>
    public Vector3 ModelScale = Vector3.One;

    public WeaponSocketDefinition? FindSocket(string name) =>
        Sockets.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    public WeaponSocketDefinition? FindSocket(WeaponSocketKind kind) => Sockets.FirstOrDefault(s => s.Kind == kind);

    /// <summary>
    /// Where a melee weapon's striking tip sits in its own frame: the Edge socket, else the far end of its farthest block
    /// rail. Null for anything that is not a blade or a blunt weapon, or has neither.
    /// </summary>
    public Vector3? MeleeTip()
    {
        if (Function.Kind is not (WeaponKind.Blade or WeaponKind.Blunt)) return null;
        if (FindSocket(WeaponSocketKind.Edge) is { } edge) return edge.Position;
        Vector3? best = null;
        float far = -1f;
        foreach (var r in BlockRails)
            foreach (var p in new[] { r.Start, r.End })
                if (p.LengthSquared() > far) { far = p.LengthSquared(); best = p; }
        return best;
    }

    /// <summary>How far the tip is past the grip (m); 0 for a weapon with no melee tip.</summary>
    public float MeleeLength() =>
        MeleeTip() is { } tip ? Vector3.Distance(tip, FindSocket(WeaponSocketKind.Grip)?.Position ?? Vector3.Zero) : 0f;

    public WeaponActionDefinition? FindAction(string name) =>
        Actions.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The action that plays while a firearm handling step runs (bound with <see cref="WeaponActionDefinition.Step"/>).</summary>
    public WeaponActionDefinition? ActionFor(FirearmStep step) =>
        step == FirearmStep.None ? null : Actions.FirstOrDefault(a => a.Step == step);
}

/// <summary>How a weapon works.</summary>
public sealed class WeaponFunction
{
    public WeaponKind Kind = WeaponKind.Firearm;

    // --- Firearms (Receiver-style) ---
    public FirearmActionType Action = FirearmActionType.SemiAuto;
    public FirearmFeedType Feed = FirearmFeedType.DetachableMagazine;
    public FirearmTriggerType Trigger = FirearmTriggerType.SingleAction;
    /// <summary>Rounds the magazine / tube / cylinder holds.</summary>
    public int Capacity = 15;
    public int SpareMagazines = 2;
    public bool ManualSafety = true;
    /// <summary>The slide / bolt locks open on the last round.</summary>
    public bool LockOpenOnEmpty = true;
    public bool StartChambered;
    /// <summary>Seconds the action takes to cycle after a shot.</summary>
    public float CycleTime = 0.08f;
    /// <summary>Recoil on the aim (radians up / sideways per shot).</summary>
    public float RecoilPitch = 0.05f;
    public float RecoilYaw = 0.02f;
    /// <summary>Weapon kick in its own frame (m/s impulse: x right, y up, z forward) and muzzle rise (rad/s impulse) for the view spring.</summary>
    public Vector3 Kick = new(0f, 0.25f, -1.6f);
    public float Rise = 9f;

    // --- Bows ---
    /// <summary>Seconds of draw for a full-power arrow.</summary>
    public float DrawSeconds = 0.6f;
    /// <summary>How far the string comes back at full draw (m).</summary>
    public float DrawLength = 0.55f;

    // --- Thrown / melee ---
    public float ThrowSpeed = 16f;
    public float Reach = 1.3f;
    /// <summary>Shields and parrying weapons: guard arc (degrees, total).</summary>
    public float GuardArcDegrees = 100f;
}

/// <summary>The melee data a weapon definition authors: what its hits are made of and how they swing.</summary>
public sealed class WeaponMelee
{
    /// <summary>Damage type of its hits when a hit shape names none.</summary>
    public Asswipe.Shared.Combat.DamageType DamageType = Asswipe.Shared.Combat.DamageType.Blade;
    public float MassKg = 1.5f;
    public float SwingSpeed = 12f;
    public float DamageMultiplier = 1f;
    public float Sharpness;
    public float Reach = 1.3f;
    /// <summary>The socket pair: which kind of socket its blows make contact with, and which its thrusts do.</summary>
    public List<ZoneKind> SocketPair = new();
}

public sealed class WeaponSocketDefinition
{
    /// <summary>Bone of the weapon's skeletal mesh the socket is attached to (empty: the weapon's root).</summary>
    public string Bone = string.Empty;
    public string Name = "Socket";
    public WeaponSocketKind Kind = WeaponSocketKind.Custom;
    /// <summary>In the weapon's frame (m).</summary>
    public Vector3 Position;
    /// <summary>In the weapon's frame. Quaternion [x, y, z, w] or Euler degrees [pitch, yaw, roll].</summary>
    public Quaternion Rotation = Quaternion.Identity;
}

public sealed class WeaponPartDefinition
{
    /// <summary>Bone of the weapon's skeletal mesh the part follows (empty: driven by its role).</summary>
    public string Bone = string.Empty;
    public string Name = "Part";
    public WeaponPartRole Role = WeaponPartRole.Frame;
    /// <summary>Box centre in the weapon's frame (m).</summary>
    public Vector3 Position;
    public Quaternion Rotation = Quaternion.Identity;
    /// <summary>Full box size (m).</summary>
    public Vector3 Size = new(0.03f, 0.03f, 0.1f);
    public Vector4 Color = new(0.15f, 0.15f, 0.16f, 1f);
}

/// <summary>
/// One action of the weapon, as a loop of keys. Channels are eased between keys; each key's <see cref="WeaponActionKey.Event"/>
/// fires once when playback passes it (and runs the weapon's mechanics: a trigger pull, dropping or seating a magazine,
/// racking, checking the chamber...).
/// </summary>
public sealed class WeaponActionDefinition
{
    public string Name = "Action";
    /// <summary>Firearm handling step this action animates in game (its duration sets the step's length). None = editor/custom only.</summary>
    public FirearmStep Step = FirearmStep.None;
    /// <summary>Plays the trigger pull and the action cycling (the first key's time is the trigger break).</summary>
    public bool OnFire;
    public bool Loop;
    public float Duration = 0.5f;
    public List<WeaponActionKey> Keys = new();
}

public sealed class WeaponActionKey
{
    /// <summary>Seconds from the start of the action.</summary>
    public float Time;
    /// <summary>How far the slide / bolt is back (m).</summary>
    public float Slide;
    /// <summary>Hammer back (0 down .. 1 cocked).</summary>
    public float Hammer;
    /// <summary>Roll of the weapon about its barrel (degrees, + = top to the left).</summary>
    public float Cant;
    /// <summary>How far the magazine has dropped out of the well (m).</summary>
    public float Magazine;
    /// <summary>Bow draw (0 rest .. 1 full).</summary>
    public float Draw;
    /// <summary>Where the off hand is: a socket name, "Pouch" (the belt), or empty for the SupportHand socket.</summary>
    public string Support = string.Empty;
    /// <summary>Fired when playback passes this key: a FirearmStep name, TriggerPull, Nock, Loose, Release, Strike, or any custom tag.</summary>
    public string Event = string.Empty;
}

/// <summary>A blocking surface along the weapon: a capsule from <see cref="Start"/> to <see cref="End"/> in the weapon's frame.</summary>
public sealed class WeaponBlockRail
{
    public string Name = "Blade";
    public Vector3 Start;
    public Vector3 End = new(0f, 0f, 0.5f);
    /// <summary>Half-thickness of the rail (m).</summary>
    public float Radius = 0.03f;
    /// <summary>Scales how much of a blocked hit the guard absorbs here (1 = the weapon's GuardAbsorb).</summary>
    public float Absorb = 1f;
    /// <summary>A hit taken on this rail in the parry window is parried (false for e.g. a grip that can only block).</summary>
    public bool CanParry = true;
}

/// <summary>
/// One hitting part of a weapon: a point (<see cref="To"/> empty: a sphere at socket <see cref="From"/>) or an edge/shaft
/// (a capsule between sockets <see cref="From"/> and <see cref="To"/>). It also parries: the same shapes that cut catch.
/// </summary>
public sealed class WeaponHitShape
{
    public string Name = "Edge";
    /// <summary>Socket the shape starts at (by name).</summary>
    public string From = string.Empty;
    /// <summary>Socket it ends at; empty = a point shape.</summary>
    public string To = string.Empty;
    /// <summary>Radius (m).</summary>
    public float Radius = 0.03f;
    /// <summary>Damage type of a hit by this part (cut, pierce, bludgeon).</summary>
    public Asswipe.Shared.Combat.DamageType Damage = Asswipe.Shared.Combat.DamageType.Blade;
    /// <summary>The kind of wound the shape leaves (crushing, piercing, hacking); empty = the one its <see cref="Damage"/> type leaves.</summary>
    public Asswipe.Shared.Combat.WoundKind? Wound;

    /// <summary>The wound this shape leaves.</summary>
    public Asswipe.Shared.Combat.WoundKind WoundOrDefault => Wound ?? Damage switch
    {
        Asswipe.Shared.Combat.DamageType.Ballistic or Asswipe.Shared.Combat.DamageType.Arrow => Asswipe.Shared.Combat.WoundKind.Piercing,
        Asswipe.Shared.Combat.DamageType.Blade => Asswipe.Shared.Combat.WoundKind.Hacking,
        _ => Asswipe.Shared.Combat.WoundKind.Crushing,
    };

    /// <summary>The damage model (armor penetration) that stands for a wound kind.</summary>
    public static Asswipe.Shared.Combat.DamageType DamageOf(Asswipe.Shared.Combat.WoundKind w) => w switch
    {
        Asswipe.Shared.Combat.WoundKind.Piercing => Asswipe.Shared.Combat.DamageType.Arrow,
        Asswipe.Shared.Combat.WoundKind.Hacking => Asswipe.Shared.Combat.DamageType.Blade,
        _ => Asswipe.Shared.Combat.DamageType.Blunt,
    };

    public bool IsPoint => string.IsNullOrEmpty(To);
}
