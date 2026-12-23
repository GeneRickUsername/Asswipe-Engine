using System.Numerics;

namespace Asswipe.Client.Graphics.Lights;

/// <summary>
/// Grids of light probes nested round the camera, each twice as wide as the one inside it, and which probes to trace next. A grid
/// moves in whole cells and a cell keeps its place in the buffer while it stays in the grid, so only those that come into range are
/// new. New ones go first; the rest are traced again in turn, the inner grid most often.
/// </summary>
public sealed class ProbeClipmap
{
    public const int Levels = 4;
    public const int X = 32, Y = 16, Z = 32, PerLevel = X * Y * Z;
    /// <summary>Metres between two probes of the inner grid.</summary>
    public const float Finest = 1f;
    /// <summary>Steps through every probe of a grid, far apart one after the other, so that no band sweeps across it.</summary>
    private const int Stride = 4099;

    private sealed class Level
    {
        /// <summary>The first cell of the grid.</summary>
        public (int X, int Y, int Z) Base;
        /// <summary>The cell each place in the buffer was last traced for.</summary>
        public readonly (int X, int Y, int Z)[] Traced = new (int, int, int)[PerLevel];
        /// <summary>Places whose cell hasn't been traced, the nearest to the camera last.</summary>
        public readonly List<int> New = [];
        public int Turn;
    }

    private readonly Level[] _levels = new Level[Levels];
    private readonly float[] _distance = new float[PerLevel];
    private bool _placed;

    public ProbeClipmap()
    {
        for (int i = 0; i < Levels; i++) _levels[i] = new Level();
        Clear();
    }

    public static float Spacing(int level) => Finest * (1 << level);
    public (int X, int Y, int Z) Base(int level) => _levels[level].Base;
    /// <summary>Probes that show nothing of where they are yet.</summary>
    public int Waiting => _levels.Sum(l => l.New.Count);

    /// <summary>Forgets what was traced (another map).</summary>
    public void Clear()
    {
        foreach (var level in _levels)
        {
            Array.Fill(level.Traced, (int.MinValue, 0, 0));
            level.New.Clear();
        }
        _placed = false;
    }

    /// <summary>Moves the grids with the camera.</summary>
    public void Follow(Vector3 camera)
    {
        for (int i = 0; i < Levels; i++)
        {
            var level = _levels[i];
            float s = Spacing(i);
            var first = ((int)MathF.Floor(camera.X / s) - X / 2, (int)MathF.Floor(camera.Y / s) - Y / 2, (int)MathF.Floor(camera.Z / s) - Z / 2);
            if (_placed && first == level.Base) continue;
            level.Base = first;
            level.New.Clear();
            for (int p = 0; p < PerLevel; p++)
            {
                var cell = Cell(i, p);
                if (level.Traced[p] == cell) continue;
                level.New.Add(p);
                _distance[p] = Vector3.DistanceSquared(Centre(i, cell), camera);
            }
            level.New.Sort((a, b) => _distance[b].CompareTo(_distance[a]));
        }
        _placed = true;
    }

    /// <summary>The world cell a place in a grid's buffer stands for now.</summary>
    public (int X, int Y, int Z) Cell(int level, int place)
    {
        static int Wrap(int at, int first, int size) => first + ((at - first) % size + size) % size;
        var b = _levels[level].Base;
        return (Wrap(place % X, b.X, X), Wrap(place / X % Y, b.Y, Y), Wrap(place / (X * Y), b.Z, Z));
    }

    public static Vector3 Centre(int level, (int X, int Y, int Z) cell) => (new Vector3(cell.X, cell.Y, cell.Z) + new Vector3(0.5f)) * Spacing(level);

    /// <summary>How many of a frame's probes go to a grid: half to the inner one, the rest shared by the others.</summary>
    public static int Share(int level, int probes) => Math.Min(PerLevel, level == 0 ? probes - probes / 2 : probes / 2 / (Levels - 1));

    /// <summary>The next probes to trace, as <c>level &lt;&lt; 16 | place</c>, at most as many as fit.</summary>
    public int Take(Span<uint> into)
    {
        int taken = 0;
        // New ones first, the inner grid's before the others'.
        for (int i = 0; i < Levels; i++)
        {
            var level = _levels[i];
            while (level.New.Count > 0 && taken < into.Length)
            {
                int place = level.New[^1];
                level.New.RemoveAt(level.New.Count - 1);
                level.Traced[place] = Cell(i, place);
                into[taken++] = (uint)(i << 16 | place);
            }
        }
        // What is left of the frame goes to the others in turn.
        int left = into.Length - taken;
        for (int i = 0; i < Levels; i++)
        {
            var level = _levels[i];
            for (int n = Share(i, left); n > 0 && taken < into.Length; n--)
            {
                int place = (int)((long)level.Turn * Stride % PerLevel);
                level.Turn = (level.Turn + 1) % PerLevel;
                if (level.Traced[place] == Cell(i, place)) into[taken++] = (uint)(i << 16 | place);
            }
        }
        return taken;
    }
}
