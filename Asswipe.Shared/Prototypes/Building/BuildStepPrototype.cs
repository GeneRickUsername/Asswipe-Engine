using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Data.Tools;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Building;

/// <summary>
/// One step of a tree (<c>- type: buildStep</c>): with this in hand, on that, for so long, it becomes something else. What
/// an object is made into next depends only on what it is now and what is held to it.
/// </summary>
public sealed class BuildStepPrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;

    /// <summary>In words, for the hint.</summary>
    public string Name = string.Empty;
    /// <summary>Block ids; empty is an empty cell. On <see cref="Item"/>s: a material or a <c>BuildPart</c>, and an entity.</summary>
    public string From = string.Empty, To = string.Empty;
    /// <summary>It is about something lying around, not a ship.</summary>
    public bool Item;
    /// <summary>Works on one side of a block that is covered side by side.</summary>
    public BuildSide Side;
    /// <summary>Works on the front of a machine shell.</summary>
    public ShellWork Shell;
    /// <summary>How many it takes of a stack that is lying there, on <see cref="Item"/>s.</summary>
    public int Takes = 1;
    /// <summary>How the part is held: 0 flat, 1 upright. Null: either way.</summary>
    public int? Turn;

    /// <summary>
    /// Mends whatever is harmed instead of making it into something else: how much integrity (0..1) a block, chair or machine gets back,
    /// and how whole this can make it. <see cref="From"/> and <see cref="To"/> are empty then.
    /// </summary>
    public float Mends, MendsTo = 1f;
    /// <summary>It mends chairs and machines that have come off, by bolting them down again, and nothing else.</summary>
    public bool Bolts;
    /// <summary>It unbolts chairs and machines, so that they can be slid around, and mends nothing.</summary>
    public bool Unbolts;

    /// <summary>What it takes out of the hand: one material.</summary>
    public Dictionary<string, int> Uses = new();
    /// <summary>What it asks of the tool in the hand, when it uses nothing.</summary>
    public Dictionary<ToolRating, int> Needs = new();
    /// <summary>Materials it leaves.</summary>
    public Dictionary<string, int> Gives = new();
    public float Seconds = 1f;
    /// <summary>What is added to the builder's side of the roll: more is easier (the skill rules count the other way).</summary>
    public int Difficulty = 90;
    public BuildBranch Branch;

    /// <summary>How it is taken apart again. Null: it can't be.</summary>
    public BuildUndo? Undo;
}

/// <summary>A step backward.</summary>
public sealed class BuildUndo
{
    public string Name = string.Empty;
    public Dictionary<ToolRating, int> Needs = new();
    /// <summary>What comes back. Null: all that was used.</summary>
    public Dictionary<string, int>? Gives;
    public float Seconds = 1f;
}
