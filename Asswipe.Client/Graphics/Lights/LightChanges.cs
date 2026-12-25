using System.Numerics;

namespace Asswipe.Client.Graphics.Lights;

/// <summary>Where light changed, and how far that reaches. Without a place it did everywhere.</summary>
public readonly record struct LightChange(int Space, Vector3 At, float Range, bool Everywhere, bool Gradual);

/// <summary>
/// Tells which lights came, went or changed. One that changes all the time, such as a torch someone carries, does so gradually. A
/// sun that creeps along, or turns round a ship that turns, counts as changed after every step. Each of those is a small one, so it is gradual too.
/// </summary>
/// <param name="steadyAfter">Seconds a light has to stay as it is for its next change to be a sudden one.</param>
/// <param name="sunStep">How far (degrees) a sun turns before it is another one.</param>
public sealed class LightChanges<T>(float steadyAfter, float sunStep) where T : notnull
{
    /// <summary>A light that moves less than this (m), or changes its strength by less than this share, is still the same.</summary>
    private const float SamePlace = 0.02f, SameStrength = 0.04f;
    /// <summary>A sun that turns more steps than this at once has jumped.</summary>
    private const float Jump = 10f;

    private sealed class Known
    {
        public LightKey Light;
        public int Space;
        public double At = double.NegativeInfinity;
        public int Look;
    }

    private readonly Dictionary<(T Id, int Space), Known> _known = new();
    private readonly float _step = MathF.Cos(sunStep * MathF.PI / 180f), _jump = MathF.Cos(MathF.Min(sunStep * Jump, 180f) * MathF.PI / 180f);
    private int _look;

    public List<LightChange> Changed { get; } = [];

    /// <summary>Starts to look at all lights there are.</summary>
    public void Begin()
    {
        _look++;
        Changed.Clear();
    }

    /// <param name="light">As it is in the coordinates of the space.</param>
    public void Look(T id, int space, in LightKey light, double now)
    {
        if (!_known.TryGetValue((id, space), out var known))
        {
            _known[(id, space)] = new Known { Light = light, Space = space, Look = _look, At = now };
            Tell(space, light, false);
            return;
        }
        known.Look = _look;
        if (Same(known.Light, light, _step)) return;
        bool gradual = now - known.At < steadyAfter || light.Everywhere && Same(known.Light, light, _jump);
        // What it lit before gets darker, and what it lights now brighter.
        if (!light.Everywhere) Tell(space, known.Light, gradual);
        Tell(space, light, gradual);
        (known.Light, known.At) = (light, now);
    }

    /// <summary>Whatever wasn't looked at is gone.</summary>
    public void End()
    {
        foreach (var (id, known) in _known.Where(k => k.Value.Look != _look).ToList())
        {
            Tell(known.Space, known.Light, false);
            _known.Remove(id);
        }
    }

    public void Clear() => _known.Clear();

    private void Tell(int space, in LightKey light, bool gradual) => Changed.Add(new LightChange(space, light.At, light.Range, light.Everywhere, gradual));

    /// <param name="turned">The cosine of how far it may have turned.</param>
    private static bool Same(in LightKey a, in LightKey b, float turned)
    {
        if (a.Everywhere != b.Everywhere || a.Position.W != b.Position.W) return false;
        Vector4 off = Vector4.Abs(a.Color - b.Color), whole = Vector4.Max(Vector4.Abs(a.Color), Vector4.Abs(b.Color));
        for (int i = 0; i < 4; i++) if (off[i] > whole[i] * SameStrength) return false;
        bool faces = a.Way == b.Way || Vector3.Dot(Vector3.Normalize(a.Way), Vector3.Normalize(b.Way)) >= turned;
        return a.Everywhere ? faces : (a.Position.W == 1f || faces) && Vector3.DistanceSquared(a.At, b.At) < SamePlace * SamePlace && a.Range == b.Range && a.Spot == b.Spot;
    }
}
