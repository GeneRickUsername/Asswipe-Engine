using Asswipe.Shared.Prototypes.Audio;
using Silk.NET.Maths;

namespace Asswipe.Client.Audio;

/// <summary>Keeps a pile that falls over from being a hundred sounds: knocks close together become one, and only the ones heard loudest play.</summary>
public sealed class KnockLimiter(ImpactRulesPrototype rules)
{
    private readonly List<Knock> _kept = [];
    private float _allowed = rules.Burst;

    public void Pass(float seconds) => _allowed = MathF.Min(rules.Burst, _allowed + rules.PerSecond * seconds);

    /// <summary>Those of one frame that may play, loudest first. Good until the next call. Empties <paramref name="knocks"/>.</summary>
    public IReadOnlyList<Knock> Take(List<Knock> knocks, Vector3D<double> listener)
    {
        _kept.Clear();
        double Heard(in Knock k) => k.Volume / Math.Max(1.0, (k.Point - listener).Length);
        knocks.Sort((a, b) => Heard(b).CompareTo(Heard(a)));
        foreach (var knock in knocks)
        {
            if (knock.Volume < rules.Silent) continue;
            int near = _kept.FindIndex(k => (k.Point - knock.Point).Length < rules.MergeDistance);
            if (near >= 0) _kept[near] = _kept[near] with { Volume = MathF.Min(1f, MathF.Sqrt(_kept[near].Volume * _kept[near].Volume + knock.Volume * knock.Volume)) };
            else if (_allowed >= 1f)
            {
                _allowed -= 1f;
                _kept.Add(knock);
            }
        }
        knocks.Clear();
        return _kept;
    }
}
