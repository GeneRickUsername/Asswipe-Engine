using System.Collections.Concurrent;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Reactions;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Data.Reactions;

/// <summary>
/// Which reactions a set of substances can have. Each reaction is filed under the substance it needs that the fewest others
/// need, and each set is looked up once, so a container that can't react costs nothing.
/// </summary>
public sealed class ReactionCatalog
{
    /// <summary>Products may weigh this share more or less than what went in.</summary>
    private const double WeighsWithin = 0.05;

    private readonly PrototypeManager _protos;
    private readonly SubstanceCatalog _substances;
    private readonly Lazy<Filed> _filed;
    private readonly ConcurrentDictionary<string, Reaction[]> _bySet = new(StringComparer.Ordinal);

    private sealed record Filed(Dictionary<string, int> Numbers, Dictionary<string, List<Reaction>> Under, List<string> Problems);

    public ReactionCatalog(PrototypeManager protos, SubstanceCatalog substances)
    {
        (_protos, _substances) = (protos, substances);
        _filed = new(File);
    }

    /// <summary>What is wrong with the reactions in the files. One with an unknown name is left out.</summary>
    public IReadOnlyList<string> Problems => _filed.Value.Problems;

    /// <summary>The reactions these substances have everything for.</summary>
    public Reaction[] Among(IEnumerable<string> substances)
    {
        var filed = _filed.Value;
        // Only what some reaction needs tells one set from another.
        var ids = substances.Where(filed.Numbers.ContainsKey).ToHashSet(StringComparer.Ordinal);
        if (ids.Count == 0) return [];
        string set = new(ids.Select(id => (char)filed.Numbers[id]).Order().ToArray());
        return _bySet.GetOrAdd(set, _ => ids.SelectMany(id => filed.Under.GetValueOrDefault(id) ?? []).Where(r => r.Needs.All(n => ids.Contains(n.Id))).ToArray());
    }

    private Filed File()
    {
        var problems = new List<string>();
        var all = new List<Reaction>();
        foreach (var kind in _protos.EnumeratePrototypes<ReactionPrototype>().OrderBy(r => r.ID, StringComparer.Ordinal)) all.AddRange(Exact(kind, problems));

        var needed = all.SelectMany(r => r.Needs).GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.Count());
        var numbers = needed.Keys.Order(StringComparer.Ordinal).Select((id, i) => (id, i)).ToDictionary(n => n.id, n => n.i, StringComparer.Ordinal);
        var under = new Dictionary<string, List<Reaction>>(StringComparer.Ordinal);
        foreach (var reaction in all)
        {
            string rarest = reaction.Needs.MinBy(n => needed[n.Id]).Id;
            if (!under.TryGetValue(rarest, out var list)) under[rarest] = list = new();
            list.Add(reaction);
        }
        return new Filed(numbers, under, problems);
    }

    private IEnumerable<Reaction> Exact(ReactionPrototype kind, List<string> problems)
    {
        List<string> Named(string name) => _protos.TryIndex<FluidPrototype>(name) != null ? [name]
            : _protos.EnumeratePrototypes<FluidPrototype>().Where(f => f.Tags.Contains(name)).Select(f => f.ID).Order(StringComparer.Ordinal).ToList();

        var unknown = kind.Needs.Keys.Where(n => Named(n).Count == 0).Concat(kind.Makes.Keys.Where(m => _protos.TryIndex<FluidPrototype>(m) == null)).ToList();
        if (unknown.Count > 0) problems.Add($"Reaction '{kind.ID}': unknown fluid {string.Join(", ", unknown)}.");
        if (kind.Needs.Count == 0 || kind.Needs.Values.Concat(kind.Makes.Values).Any(l => l <= 0f)) problems.Add($"Reaction '{kind.ID}': needs something, and every amount has to be above 0.");
        else if (unknown.Count == 0)
        {
            IEnumerable<(string, double)[]> mixes = [[]];
            foreach (var (name, litres) in kind.Needs) mixes = mixes.SelectMany(m => Named(name).Select(id => m.Append((id, (double)litres)).ToArray())).ToList();
            var makes = kind.Makes.Select(m => (m.Key, (double)m.Value)).ToArray();
            double Weighs(IEnumerable<(string Id, double Litres)> mix) => mix.Sum(m => m.Litres * _substances[m.Id].KgPerLitre);
            foreach (var needs in mixes.Where(m => m.Select(n => n.Item1).Distinct().Count() == m.Length))
            {
                double goesIn = Weighs(needs), comesOut = Weighs(makes);
                if (Math.Abs(comesOut - goesIn) > goesIn * WeighsWithin) problems.Add($"Reaction '{kind.ID}': {goesIn:0.####} kg go in and {comesOut:0.####} kg come out.");
                yield return new Reaction(kind, needs, makes);
            }
        }
    }
}
