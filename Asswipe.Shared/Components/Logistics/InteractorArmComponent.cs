using System.Numerics;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Logistics;

public enum InteractorMode : byte
{
    /// <summary>Grabs nearby loose items and places them at the target position or onto a belt/loader.</summary>
    PickAndPlace = 0,
    /// <summary>Operates a nearby machine control (lever, button, switch) driven by the PCB board.</summary>
    OperateControl = 1,
    /// <summary>Actuates a held tool or mounted weapon toward the aim point.</summary>
    UseToolOrWeapon = 2
}

/// <summary>
/// Articulated multi-function robotic arm (<c>- type: InteractorArm</c>) controlled by a PCB board / chip.
/// Unlike simple Factorio inserters, an Interactor can pick/place world items, operate machine controls, or wield tools &amp; weapons.
/// </summary>
[NotReplicated]
public struct InteractorArmComponent : IComponent
{
    public float Reach = 2.2f;
    public float MoveSpeed = 4.0f;
    public InteractorMode Mode = InteractorMode.PickAndPlace;
    public bool RequirePower = true;
    public string PowerNet = "power";
    public Vector3 RestOffset = new(0f, 1.0f, 0.6f);

    [YamlIgnore] public Vector3 LocalEndEffector;
    [YamlIgnore] public Entity HeldItem;
    [YamlIgnore] public float Cooldown;

    public InteractorArmComponent() { }
}
