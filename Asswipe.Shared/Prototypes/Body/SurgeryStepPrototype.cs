using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Data.Tools;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>
/// One step of surgery (<c>- type: surgeryStep</c>): with this in hand, on a wound like that, for so long. Like building,
/// what comes next depends only on how the wound is and what is held to it.
/// </summary>
public sealed class SurgeryStepPrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;
    public string Name = string.Empty;
    public SurgeryDeed Does;
    public MedicBranch Branch;

    /// <summary>The kinds of wound it is for. Empty: it isn't about a wound.</summary>
    public List<string> Wounds = [];
    /// <summary>Bones (without their side) it is for. Empty: all.</summary>
    public List<string> Bones = [];
    /// <summary>The kinds of organ it is for. Empty: any.</summary>
    public List<OrganKind> Organs = [];
    /// <summary>How the wound has to be. Null: either way.</summary>
    public WoundLayer? Layer;
    public bool? Stuck, Dirty, Set;

    /// <summary>How the arm or leg has to be, for steps about one. Null: either way.</summary>
    public LimbState? Limb;
    public bool? Tied, Machine;
    /// <summary>It puts the loose part in hand into the body.</summary>
    public bool PutsPart;
    /// <summary>The workmanship rules it is rolled by. Empty: those of medicine.</summary>
    public string Workmanship = string.Empty;

    /// <summary>What it uses up, or else what it asks of the tool.</summary>
    public Dictionary<string, int> Uses = new();
    public Dictionary<ToolRating, int> Needs = new();
    public float Seconds = 2f;
    /// <summary>What is added to the medic's side of the roll: more is easier.</summary>
    public int Difficulty = 40;

    /// <summary>What someone who is awake feels, as a blow of this much damage.</summary>
    public float Pain = 10f;
    /// <summary>Damage it does by itself, and the kind and damage of the wound that it leaves when it goes wrong.</summary>
    public float Hurts;
    public string Harm = "Cut";
    public float HarmDamage = 8f;
    /// <summary>What it bleeds, against a new cut as bad.</summary>
    public float Bleeds;
    /// <summary>Health it gives an organ.</summary>
    public float Mends;

    public bool Fits(Wound wound) =>
        !wound.Shut && Wounds.Contains(wound.Type.ID) && FitsBone(wound.Bone)
        && (Layer ?? wound.Layer) == wound.Layer && (Stuck ?? wound.Stuck.Count > 0) == wound.Stuck.Count > 0 && (Set ?? wound.Set) == wound.Set;

    public bool FitsBone(string bone) => Bones.Count == 0 || Bones.Contains(LimbConditionComponent.WithoutSide(bone));
}
