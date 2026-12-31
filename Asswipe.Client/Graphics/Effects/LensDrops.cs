using System.Numerics;
using System.Runtime.CompilerServices;

namespace Asswipe.Client.Graphics.Effects;

/// <summary>The drops that run over the lens, for the graphics card: xy where one is and zw where its trail ends. In heights of the picture from the top left, down is +y.</summary>
[InlineArray(LensDrops.Most)]
public struct RunningDrops { private Vector4 _first; }

/// <summary>
/// The water that runs over a wet lens: a sheet that runs off, and the drops after it. Both go where gravity pulls them across the lens, so they
/// go sideways when the camera rolls, slowly when it looks up or down, and nowhere without gravity.
/// </summary>
public sealed class LensDrops
{
    /// <summary>As many as in view.glsl.</summary>
    public const int Most = 24;
    /// <summary>Where a drop is that isn't there.</summary>
    private static readonly Vector4 Gone = new(-9f);
    /// <summary>A pull weaker than this (1 is the whole of normal gravity) doesn't get a drop going, and a stronger one than <see cref="Hardest"/> runs no faster.</summary>
    private const float Sticks = 0.06f, Hardest = 2f;
    /// <summary>How fast (picture heights a second) the slowest and the fastest drop run, and the sheet.</summary>
    private const float Slow = 0.08f, Fast = 0.35f, SheetSpeed = 1.7f;
    /// <summary>How far (heights) the sheet runs until it is off, and the seconds it takes to thin out where nothing pulls.</summary>
    private const float SheetLength = 1.5f, SheetDries = 5f;
    /// <summary>How fast a trail follows its drop (1/s), how much a drop wanders to the sides, and how far out of the picture it is gone (heights).</summary>
    private const float Follows = 2.2f, Wanders = 0.35f, Margin = 0.06f;

    private readonly Random _random = new(5);
    private readonly float[] _speed = new float[Most];
    private RunningDrops _at;
    private float _time;

    public LensDrops() => Dry();

    public RunningDrops At => _at;
    /// <summary>How much of the sheet is left (0..1), the way it goes, one long, and how far it went (heights).</summary>
    public float Sheet { get; private set; }
    public Vector2 Way { get; private set; } = Vector2.UnitY;
    public float Ran { get; private set; }

    public Vector4 this[int drop] => _at[drop];

    /// <summary>The part of gravity that pulls across the lens, right and down in the picture.</summary>
    /// <param name="gravity">Where it pulls and how much, 1 being normal.</param>
    public static Vector2 Across(Vector3 gravity, Vector3 right, Vector3 up) => new(Vector3.Dot(gravity, right), -Vector3.Dot(gravity, up));

    /// <summary>It has just come out of the water.</summary>
    /// <param name="aspect">How many heights the picture is wide.</param>
    public void Soak(float aspect)
    {
        (Sheet, Ran) = (1f, 0f);
        for (int i = 0; i < Most; i++) Put(i, new Vector2(_random.NextSingle() * aspect, _random.NextSingle()));
    }

    public void Dry()
    {
        Sheet = 0f;
        for (int i = 0; i < Most; i++) _at[i] = Gone;
    }

    /// <param name="pull">From <see cref="Across"/>.</param>
    /// <param name="wet">How wet the lens still is (0..1).</param>
    public void Step(float dt, Vector2 pull, float wet, float aspect)
    {
        if (wet <= 0f) { Dry(); return; }
        _time += dt;
        float strong = pull.Length();
        var way = strong > 1e-4f ? pull / strong : Vector2.Zero;
        strong = strong < Sticks ? 0f : MathF.Min(strong, Hardest);
        if (strong > 0f) Way = way;
        Ran += strong * SheetSpeed * dt;
        Sheet = MathF.Max(0f, Sheet - dt * (strong * SheetSpeed / SheetLength + 1f / SheetDries));
        for (int i = 0; i < Most; i++)
        {
            var (head, tail) = (new Vector2(_at[i].X, _at[i].Y), new Vector2(_at[i].Z, _at[i].W));
            if (head.X < -5f) continue;
            float side = Wanders * MathF.Sin(_time * 2.3f + i * 1.7f);
            head += (way + new Vector2(-way.Y, way.X) * side) * (strong * _speed[i] * dt);
            tail += (head - tail) * (1f - MathF.Exp(-Follows * dt));
            _at[i] = new Vector4(head, tail.X, tail.Y);
            if (head.X > -Margin && head.X < aspect + Margin && head.Y > -Margin && head.Y < 1f + Margin) continue;
            // Another comes in where the water comes from, for as long as there is enough of it.
            if (_random.NextSingle() < wet) Put(i, Enter(way, aspect)); else _at[i] = Gone;
        }
    }

    private void Put(int drop, Vector2 at)
    {
        _at[drop] = new Vector4(at, at.X, at.Y);
        _speed[drop] = float.Lerp(Slow, Fast, _random.NextSingle());
    }

    /// <summary>A place on one of the edges that the water comes from. The more an edge faces that way, the more often it is that one.</summary>
    private Vector2 Enter(Vector2 way, float aspect)
    {
        float along = _random.NextSingle(), top = MathF.Abs(way.Y) * aspect, side = MathF.Abs(way.X);
        return _random.NextSingle() * (top + side) < top ? new Vector2(along * aspect, way.Y > 0f ? 0f : 1f) : new Vector2(way.X > 0f ? 0f : aspect, along);
    }
}
