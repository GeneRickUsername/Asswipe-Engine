using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Maps;

/// <summary>How the Map Editor and the spawn menu handle (<c>- type: mapEditorRules</c>).</summary>
public sealed class MapEditorRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>What the grid can be (m).</summary>
    public float[] Grids = [0.25f, 0.5f, 1f, 2f, 10f, 100f, 1_000f, 10_000f, 100_000f, 1_000_000f];
    /// <summary>The furthest the view zooms out (m).</summary>
    public float MaxDistance = 40_000_000f;
    /// <summary>Metres a second the ghost flies for every metre the view is zoomed out, how slow that gets at least, and how many times faster with Shift.</summary>
    public float FlySpeed = 0.6f, SlowestFlight = 3f, FastFlight = 4f;
    /// <summary>How far (m) the mouse finds a surface to put things on.</summary>
    public float Reach = 500_000f;
    /// <summary>What the time button goes through: how many times faster than the clock the sky of the map goes.</summary>
    public double[] TimeSpeeds = [1, 0, 60, 600];
    /// <summary>How long (s) something that was put down has to lie still before where it lies is written into the map.</summary>
    public float SettleSeconds = 0.5f;
    /// <summary>How long (s) between two clicks on a level counts as going into it.</summary>
    public float DoubleClick = 0.4f;
}
