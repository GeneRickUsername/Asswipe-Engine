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

    // ---- the view over a planet ----

    /// <summary>How much nearer a notch of the wheel brings the view, as a power of e.</summary>
    public float ZoomStep = 0.14f;
    /// <summary>The wheel heads for the ground under the mouse when that is at most this many times as far away as what is looked at. Else it only comes nearer to that.</summary>
    public float ZoomToMouse = 4f;
    /// <summary>The wheel brings the view no nearer to bare ground than this (m). The view stays this high (m) over the ground.</summary>
    public float NearestGround = 2f, EyeHeight = 0.3f;
    /// <summary>From this many radii away the view begins to turn to look straight down, and from the second on it does.</summary>
    public float TiltFrom = 0.3f, TiltTo = 1.2f;
    /// <summary>A planet is looked at from this many radii over its ground.</summary>
    public float PlanetFrom = 1.9f;
    /// <summary>Further out from a planet than this (radii from its middle) the view is out in space.</summary>
    public float PlanetReach = 3f;
    /// <summary>How long (s) the view flies to a place, and how steeply (radians) it looks down on it.</summary>
    public float FlightSeconds = 0.9f, FlightPitch = 0.65f;
    /// <summary>A double click on the ground brings the view to this share of its distance.</summary>
    public float DiveShare = 0.25f;
    /// <summary>How far (m) a town and other places without a size are looked at from.</summary>
    public float TownFrom = 180f, PlaceFrom = 28f;
    /// <summary>Pixels the mouse goes before a click is a drag.</summary>
    public float DragFrom = 4f;
    /// <summary>Within so many pixels the mouse takes hold of a point of a road.</summary>
    public float NodePick = 9f;
    /// <summary>What is dragged further than this (m) is turned to stand upright there too.</summary>
    public float LeansAfter = 100f;
    /// <summary>Places have their names on the map when they are looked at from further than this (m). At most so many names are shown.</summary>
    public float NamesFrom = 250f;
    public int MostNames = 40;
    /// <summary>From further than this (m) what stands on the ground is too small for handles.</summary>
    public float HandlesTo = 3_000f;

    // ---- working on a planet ----

    /// <summary>Nearer than this (m) there is a flat patch to work on, which stays until the view is so far (m) from its middle.</summary>
    public float WorkFrom = 2_000f, WorkReach = 1_500f;
    /// <summary>The lines of its grid are about this share of the view's distance apart.</summary>
    public float GridShare = 0.1f;
    /// <summary>What is no higher than this (m) over the ground stays so high over it when it is moved sideways.</summary>
    public float GroundedTo = 100f;
    /// <summary>When a pixel is more than this (m), a click to place something only flies there. It is then looked at from so far (m) at most.</summary>
    public float PlacePixel = 0.5f, PlaceView = 150f;
    /// <summary>Steeper ground than this (degrees) is warned about when something is put on it.</summary>
    public float PlaceSteepest = 20f;
    /// <summary>The dots that colour the ground: how many in a row, how many times the view's distance they reach, and how many are worked out a frame.</summary>
    public int GroundDots = 48, GroundDotsAFrame = 150;
    public float GroundDotsReach = 1.6f;
    /// <summary>Ground this steep (degrees) has the last colour.</summary>
    public float SteepestShown = 45f;
    /// <summary>What "Find a site" offers: sizes (m) and steepest slopes (degrees).</summary>
    public float[] SiteSizes = [25f, 50f, 100f, 250f, 500f, 1_000f], SiteSlopes = [3f, 6f, 12f, 20f];
    /// <summary>How near (m) water is at a coast.</summary>
    public float CoastWithin = 500f;
    /// <summary>How many places of the planet are tried, how many of them are listed, and how many radii they are apart.</summary>
    public int SitePoints = 6_000, MostSites = 12;
    public float SitesApart = 0.05f;
}
