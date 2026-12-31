using Asswipe.Shared.Prototypes.Building;

namespace Asswipe.Shared.Data.Building;

/// <summary>Every step and its way back, by what they start from.</summary>
public sealed class BuildCatalog
{
    private readonly Dictionary<(string From, bool Item), List<BuildMove>> _moves = new();

    private readonly List<BuildMove> _mends = [];

    public BuildCatalog(IEnumerable<BuildStepPrototype> steps)
    {
        foreach (var step in steps)
        {
            if (step.Mends > 0f || step.Unbolts)
            {
                _mends.Add(new BuildMove(step, false));
                continue;
            }
            Add(new BuildMove(step, false));
            if (step.Undo != null) Add(new BuildMove(step, true));
        }
    }

    private void Add(BuildMove move)
    {
        // The last weld turns a block into the next one, so that one can be opened up again too.
        string[] from = move is { Undo: true, Step.Side: BuildSide.Weld or BuildSide.Seam } ? [move.From, move.To] : [move.From];
        foreach (string id in from.Distinct())
        {
            if (!_moves.TryGetValue((id, move.Step.Item), out var list)) _moves[(id, move.Step.Item)] = list = new();
            list.Add(move);
        }
    }

    /// <summary>What can be done with anything that is harmed, or that is bolted down.</summary>
    public IReadOnlyList<BuildMove> Mends => _mends;

    /// <summary>What can be done with a block (empty: with an empty cell).</summary>
    public IReadOnlyList<BuildMove> OnBlock(string block) => _moves.TryGetValue((block, false), out var list) ? list : [];

    /// <summary>What can be done with something loose: a material, or a part by its id.</summary>
    public IReadOnlyList<BuildMove> OnItem(string id) => id.Length > 0 && _moves.TryGetValue((id, true), out var list) ? list : [];
}
