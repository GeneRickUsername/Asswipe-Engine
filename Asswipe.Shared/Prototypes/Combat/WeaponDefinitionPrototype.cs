using System.Numerics;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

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

    /// <summary>Weapon archetype/class for part-compatibility filtering (e.g. Rifle, Pistol, Revolver, Heavy, Bow, Melee).</summary>
    public string Archetype = string.Empty;

    /// <summary>Skeleton (entity prototype) the editor previews it on.</summary>
    public string Preview = "PlayerEntity";
    /// <summary>Default melee moveset. Empty inherits the combat component.</summary>
    public string MeleeGraph = string.Empty;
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
    /// <summary>How the action works, part by part. Null: the plain steps of FirearmMechanics, posed by <see cref="Actions"/>.</summary>
    public WeaponMechanism? Mechanism;
    /// <summary>Optional Shell-Glue Spine outer shroud wrapping complex or multi-barrel assemblies.</summary>
    public WeaponShellSpineSpec? ShellSpine;
    /// <summary>A bow's string, limbs and arrow, as bones of <see cref="Skeleton"/>.</summary>
    public WeaponBow? Bow;
    /// <summary>Colours of the <see cref="Skeleton"/> model's materials, by slot.</summary>
    public List<MaterialSlot> Materials = new();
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
    /// <summary>Modular 3D parts authored in the Arms Workshop (receivers, barrels, sights, stocks, grips, imported .glb internals).</summary>
    public List<ModularWeaponPartSpec> ModularParts = new();
    /// <summary>In-game procedurally generated helical springs defined by physical Diameter, Length, Wire, Coils, and DrivenBy part.</summary>
    public List<WeaponProceduralSpring> ProceduralSprings = new();

    public WeaponSocketDefinition? FindSocket(string name) =>
        Sockets.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    public WeaponSocketDefinition? FindSocket(WeaponSocketKind kind) => Sockets.FirstOrDefault(s => s.Kind == kind);

    /// <summary>
    /// Where a melee weapon's striking tip sits in its own frame: the Edge socket, else the far end of its farthest block
    /// rail. Null for anything that is not a blade or a blunt weapon, or has neither.
    /// </summary>
    public Vector3? MeleeTip()
    {
        if (Function.Kind == WeaponKind.Firearm) return FindSocket(WeaponSocketKind.Muzzle)?.Position;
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

/// <summary>One procedurally generated helical spring inside a weapon Receiver, rendered live on the GPU and compressed by <see cref="DrivenBy"/>.</summary>
public sealed class WeaponProceduralSpring
{
    public string Name = "RecoilSpring";
    /// <summary>Anchor point in weapon/receiver local space (m).</summary>
    public Vector3 Start = new(0f, 0.052f, -0.02f);
    /// <summary>Unit direction along which the spring extends from <see cref="Start"/>.</summary>
    public Vector3 Axis = Vector3.UnitZ;
    /// <summary>Outer coil diameter (m).</summary>
    public float Diameter = 0.012f;
    /// <summary>Free / relaxed length (m).</summary>
    public float Length = 0.095f;
    /// <summary>Wire thickness / diameter (m).</summary>
    public float WireDiameter = 0.0014f;
    /// <summary>Number of active helical turns.</summary>
    public float Coils = 14f;
    /// <summary>Optional MechanismPart name (e.g. Bolt, Slide, Hammer) whose X travel compresses this spring live.</summary>
    public string DrivenBy = "Bolt";
    /// <summary>RGB metallic color of the spring wire.</summary>
    public Vector3 Color = new(0.78f, 0.64f, 0.24f);
}


