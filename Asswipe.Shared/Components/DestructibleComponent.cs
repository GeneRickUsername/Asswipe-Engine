using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components;

/// <summary>
/// Marks an entity (torso, machine, container, vehicle part) with structural integrity (<c>- type: Destructible</c>).
/// When <see cref="Integrity"/> reaches 0, <see cref="Asswipe.Client.Systems.Physics.DestructionScatterSystem"/> detaches
/// all child entities (organs, limbs, PCB boards, doodads, stored items) and scatters them with inherited velocity + burst
/// before despawning the destroyed parent.
/// </summary>
public struct DestructibleComponent : IComponent
{
    public float Integrity = 100f;
    public float MaxIntegrity = 100f;
    /// <summary>Outward radial burst speed (m/s) applied to detached children on destruction.</summary>
    public float ScatterSpeed = 4.5f;
    /// <summary>When true, also applies an upward pop and random tumble spin to scattered parts.</summary>
    public bool Explosive = false;
    [YamlIgnore] public bool Destroyed;

    public DestructibleComponent() { }
}
