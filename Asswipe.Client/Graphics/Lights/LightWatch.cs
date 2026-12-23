using System.Numerics;

namespace Asswipe.Client.Graphics.Lights;

/// <summary>
/// Tells which lights have come, gone or changed, so that only the light they throw is traced again. A sun that creeps along
/// counts as changed after every step.
/// </summary>
/// <param name="steadyAfter">Seconds a light has to stay as it is to count. The ones there at the start do at once.</param>
/// <param name="sunStep">How far (degrees) a sun turns before it is another one.</param>
public sealed class LightWatch(float steadyAfter, float sunStep)
{
    private readonly Dictionary<LightKey, double> _seen = new();
    private readonly HashSet<LightKey> _steady = [], _now = [];
    private readonly List<LightKey> _gone = [];
    private readonly float _step = MathF.Cos(sunStep * MathF.PI / 180f);
    private bool _started;

    /// <summary>The lights that came or went in the last look.</summary>
    public List<LightKey> Changed { get; } = [];
    /// <summary>Which of the lights in the last look count.</summary>
    public List<int> Steady { get; } = [];

    public void Look(IReadOnlyList<LightKey> lights, double time)
    {
        Changed.Clear();
        Steady.Clear();
        _now.Clear();
        for (int i = 0; i < lights.Count; i++)
        {
            var light = Known(lights[i]);
            _now.Add(light);
            if (_seen.TryAdd(light, time) && !_started || time - _seen[light] >= steadyAfter)
            {
                if (_steady.Add(light)) Changed.Add(light);
            }
            if (_steady.Contains(light)) Steady.Add(i);
        }
        _gone.Clear();
        foreach (var light in _seen.Keys) if (!_now.Contains(light)) _gone.Add(light);
        foreach (var light in _gone)
        {
            _seen.Remove(light);
            if (_steady.Remove(light)) Changed.Add(light);
        }
        _started |= lights.Count > 0;
    }

    /// <summary>A sun that has hardly turned is still the one we know.</summary>
    private LightKey Known(in LightKey light)
    {
        if (!light.Everywhere) return light;
        foreach (var known in _seen.Keys)
            if (known.Everywhere && known.Color == light.Color && Vector3.Dot(Vector3.Normalize(known.Way), Vector3.Normalize(light.Way)) >= _step) return known;
        return light;
    }
}
