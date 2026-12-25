using System.Numerics;

namespace Asswipe.Shared.Components.Planet;

/// <summary>
/// The sea of a planet (<c>- type: Ocean</c>, beside <see cref="PlanetComponent"/>, whose <see cref="PlanetComponent.WaterLevelRatio"/> says how high
/// it stands). The waves follow from these numbers and the shared clock alone (<see cref="Asswipe.Shared.Data.Ocean.WaveSpectrum"/>), so everyone has the same.
/// </summary>
public struct OceanComponent : IComponent
{
    /// <summary>Wind over the water (m/s). It blows east round the planet, turned by <see cref="WindAngle"/> (degrees).</summary>
    public float WindSpeed = 9f, WindAngle = 20f;
    /// <summary>How far the wind has blown over water (m). Farther makes longer, higher waves.</summary>
    public float Fetch = 60_000f;
    /// <summary>How much crests are sharpened. 0 leaves round waves.</summary>
    public float Choppiness = 1f;
    public int Seed = 1;
    /// <summary>The waves are made in three sizes, each a square that repeats (m).</summary>
    public Vector3 Tiles = new(397f, 61f, 9.3f);
    /// <summary>Farther from the camera than this (m) the sea is only a height, without waves.</summary>
    public float WaveReach = 1500f;
    /// <summary>The water's color where it is deep and at the shore, and how deep it is where most of the way to the deep one is gone (m).</summary>
    public Vector3 DeepColor = new(0.006f, 0.035f, 0.07f), ShallowColor = new(0.06f, 0.26f, 0.27f);
    public float ClearDepth = 5f;
    /// <summary>How rough water without any waves is.</summary>
    public float Roughness = 0.08f;
    /// <summary>Crests foam where the water is squeezed to less than this share of its width, and fully at <see cref="FoamFull"/>.</summary>
    public float FoamFrom = 0.55f, FoamFull = 0.15f;

    /// <summary>Under water: the share of each colour that a metre takes, how much murk a metre adds, the color of what floats in it, and how much of the sun's light gets into it. How dark and blue the deep looks follows from these.</summary>
    public Vector3 Absorbs = new(0.25f, 0.05f, 0.03f), MurkColor = new(0.2f, 0.36f, 0.42f);
    public float Murk = 0.06f, MurkSun = 0.5f;

    /// <summary>How fast the strong currents are (m/s), and how deep it is where only a third of that is left (m) (<see cref="Asswipe.Shared.Data.Ocean.CurrentMap"/>).</summary>
    public float CurrentSpeed = 1.2f, CurrentDepth = 30f;
    /// <summary>How wide the currents along a coast are (radians round the planet), and how strong the whirls are beside them.</summary>
    public float CurrentEdge = 0.08f, Eddies = 0.35f;
    /// <summary>How much foam shows the way the water flows, at the speed of a strong current.</summary>
    public float Streaks = 0.35f;

    public OceanComponent() { }
}
