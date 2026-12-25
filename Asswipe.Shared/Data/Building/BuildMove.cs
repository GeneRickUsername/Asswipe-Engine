using Asswipe.Shared.Data.Tools;
using Asswipe.Shared.Prototypes.Building;

namespace Asswipe.Shared.Data.Building;

/// <summary>A step, forward or backward.</summary>
public sealed record BuildMove(BuildStepPrototype Step, bool Undo)
{
    public string Id => Undo ? "-" + Step.ID : Step.ID;
    public string Name => Undo ? Step.Undo!.Name : Step.Name;
    /// <summary>Work on a machine leaves it the same machine, so its way back starts from that too.</summary>
    public string From => Undo && Step.Shell == ShellWork.None ? Step.To : Step.From;
    public string To => Undo ? Step.From : Step.To;
    /// <summary>However a part is held, it comes off the same.</summary>
    public int? Turn => Undo ? null : Step.Turn;
    public float Seconds => Undo ? Step.Undo!.Seconds : Step.Seconds;
    public IReadOnlyDictionary<string, int> Uses => Undo ? Nothing : Step.Uses;
    public IReadOnlyDictionary<string, int> Gives => Undo ? Step.Undo!.Gives ?? Step.Uses : Step.Gives;
    public IReadOnlyDictionary<ToolRating, int> Needs => Undo ? Step.Undo!.Needs : Step.Needs;

    private static readonly Dictionary<string, int> Nothing = new();
}
