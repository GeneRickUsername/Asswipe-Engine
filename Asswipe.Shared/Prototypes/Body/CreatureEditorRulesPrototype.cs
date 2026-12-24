using Asswipe.Shared.Components.Body;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>What the Creature Editor offers and how it handles (<c>- type: creatureEditorRules</c>).</summary>
public sealed class CreatureEditorRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>What an organ of each kind starts as. The bone and offset are only for one that isn't put in with the mouse.</summary>
    public List<OrganDefinition> Organs { get; set; } = new();
    /// <summary>Kinds that come as a left and a right one.</summary>
    public List<OrganKind> Pairs { get; set; } = new();
    /// <summary>Steps of the arrows (m), the rings (degrees) and the size handles (m).</summary>
    public float MoveSnap { get; set; } = 0.0025f;
    public float TurnSnap { get; set; } = 5f;
    public float SizeSnap { get; set; } = 0.0025f;
    /// <summary>How deep (m) organs may be in each other, or in the skin, before it counts as clipping.</summary>
    public float ClipAllowed { get; set; } = 0.001f;

    /// <summary>Steps of a body part: place (m) and size (a share of how it was made).</summary>
    public float PartMoveSnap { get; set; } = 0.005f;
    public float PartSizeSnap { get; set; } = 0.05f;
    public float LeastPartSize { get; set; } = 0.2f;
    /// <summary>The blend (m) of a new part, and the widest there can be.</summary>
    public float PartBlend { get; set; } = 0.06f;
    public float MostBlend { get; set; } = 0.3f;
    /// <summary>The thinnest and the thickest that clay gets (m), and how much a notch of the wheel changes it.</summary>
    public float LeastClay { get; set; } = 0.02f;
    public float MostClay { get; set; } = 1f;
    public float ClayStep { get; set; } = 0.06f;
    /// <summary>How many times bigger a pattern gets with one press.</summary>
    public float PatternStep { get; set; } = 1.25f;
    /// <summary>Trying a creature out: how fast it turns (degrees per second), how long each joint bends (s), and the cut of a click.</summary>
    public float TryTurn { get; set; } = 160f;
    /// <summary>The share of its speed it keeps while it faces away from where it is told to go.</summary>
    public float TryCreep { get; set; } = 0.2f;
    public float BendSeconds { get; set; } = 1.6f;
    public float CutDamage { get; set; } = 14f;
    public float CutMass { get; set; } = 1.5f;
    public float CutSpeed { get; set; } = 8f;
    public float CutSharpness { get; set; } = 0.9f;
    /// <summary>How deep the root of a part goes into the skin it is put on, as a share of the root's radius.</summary>
    public float RootDepth { get; set; } = 1.2f;
}
