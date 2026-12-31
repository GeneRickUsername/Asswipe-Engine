using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Engine;
using Asswipe.Shared.YAML;

namespace Asswipe.IntegrationTests;

/// <summary>Shared prototype/substance loader and simple voxel room ground for spill, cleaning, reaction, and atmosphere unit tests.</summary>
internal static class Blocks
{
    private static readonly Lazy<PrototypeManager> Loaded = new(() =>
    {
        var protos = new PrototypeManager(Arch.Core.World.Create(), new ComponentRegistry());
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Body"));
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Reactions"));
        return protos;
    });

    public static PrototypeManager Protos => Loaded.Value;
    private static readonly Lazy<SubstanceCatalog> Known = new(() => new SubstanceCatalog(Protos));
    public static SubstanceCatalog Substances => Known.Value;

    public static readonly Dictionary<string, float> Breathable = new()
    {
        ["Nitrogen"] = 0.78f,
        ["Oxygen"] = 0.21f,
        ["Argon"] = 0.01f,
    };

    /// <summary>A sealed box with this much room inside; its inside starts at (1, 1, 1).</summary>
    public static string[][] Box(int width, int height, int depth)
    {
        string full = new('#', width + 2), hollow = "#" + new string('.', width) + "#";
        var lid = Enumerable.Repeat(full, depth + 2).ToArray();
        var ring = Enumerable.Repeat(hollow, depth).Prepend(full).Append(full).ToArray();
        return Enumerable.Repeat(ring, height).Prepend(lid).Append(lid).ToArray();
    }

    public static BoxGround Ground(string[][] floors, double temperature = 20.0, double pressure = 101.325) =>
        new(floors, temperature, pressure);

    /// <summary>Simple mutable voxel room implementing <see cref="ISpillGround"/> for SpillMap/Cleaning/Powder unit tests.</summary>
    public sealed class BoxGround : ISpillGround
    {
        private readonly HashSet<SpillCell> _solid = new();
        private double _temperature;

        public BoxGround(string[][] floors, double temperature = 20.0, double pressure = 101.325)
        {
            _temperature = temperature;
            OutsidePressure = pressure;
            for (int y = 0; y < floors.Length; y++)
            for (int z = 0; z < floors[y].Length; z++)
            for (int x = 0; x < floors[y][z].Length; x++)
                if (floors[y][z][x] == '#') _solid.Add(new SpillCell(x, y, z));
        }

        public double OutsidePressure { get; set; }
        public bool IsSolid(SpillCell cell) => _solid.Contains(cell);
        public void SetSolid(SpillCell cell, bool solid) { if (solid) _solid.Add(cell); else _solid.Remove(cell); }

        public bool Open(SpillCell cell, CardinalSide side) => !IsSolid(cell) && !IsSolid(cell.Next(side));
        public float? Floor(SpillCell cell) => IsSolid(cell.Next(CardinalSide.Down)) ? 0f : null;
        public double? Temperature(SpillCell cell, CardinalSide side) => _temperature;
        public void Warm(SpillCell cell, CardinalSide side, double heat) { }
    }
}
