using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Audio;

/// <summary>Which comm units say again what someone said. Units reach each other in the same solar system, and in others that open
/// wormholes lead to.</summary>
public sealed class CommNet
{
    private readonly List<CommUnit> _units = [];
    private readonly Dictionary<string, string> _joined = new();
    private readonly HashSet<(int Channel, string Star)> _on = [];

    public IReadOnlyList<CommUnit> Units => _units;
    /// <summary>The furthest any of them hears and carries (m).</summary>
    public float Hears { get; private set; }
    public float Carries { get; private set; }

    public void Clear()
    {
        _units.Clear();
        _joined.Clear();
        Hears = Carries = 0f;
    }

    public void Add(in CommUnit unit)
    {
        if (unit.Channel <= 0) return;
        _units.Add(unit);
        (Hears, Carries) = (MathF.Max(Hears, unit.Hears), MathF.Max(Carries, unit.Carries));
    }

    /// <summary>A wormhole leads from one star to another.</summary>
    public void Join(string star, string other)
    {
        if (star.Length == 0 || other.Length == 0) return;
        (star, other) = (Root(star), Root(other));
        if (star != other) _joined[star] = other;
    }

    public bool Reaches(string star, string other) => star.Length == 0 || other.Length == 0 || Root(star) == Root(other);

    /// <summary>Finds the units that say it. The ones that heard it themselves stay silent, or they would howl.</summary>
    /// <param name="apart">How far something seems from the speaker (m), or infinitely far when no sound gets there.</param>
    public void Answering(Entity speaker, Func<Vector3D<double>, double> apart, List<CommUnit> into)
    {
        into.Clear();
        _on.Clear();
        foreach (var unit in _units) if (Heard(unit)) _on.Add((unit.Channel, unit.Star));
        if (_on.Count == 0) return;
        foreach (var unit in _units)
            if (!Heard(unit) && _on.Any(o => o.Channel == unit.Channel && Reaches(o.Star, unit.Star))) into.Add(unit);

        bool Heard(in CommUnit unit) => unit.Worn && unit.Holder == speaker || apart(unit.At) <= unit.Hears;
    }

    /// <summary>The one unit a listener hears it from best. Null when none is near enough.</summary>
    /// <param name="apart">How far something seems from the listener (m), or infinitely far when no sound gets there.</param>
    public static CommUnit? Nearest(IReadOnlyList<CommUnit> saying, Entity listener, Func<Vector3D<double>, double> apart, float margin)
    {
        CommUnit? found = null;
        double nearest = double.PositiveInfinity;
        foreach (var unit in saying)
        {
            if (unit.Worn && unit.Holder == listener) return unit;
            double off = apart(unit.At);
            if (off > unit.Carries + margin || off >= nearest) continue;
            (found, nearest) = (unit, off);
        }
        return found;
    }

    private string Root(string star)
    {
        while (_joined.TryGetValue(star, out var next)) star = next;
        return star;
    }
}
