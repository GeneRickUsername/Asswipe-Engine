using System.Numerics;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Arbitrary-depth recursive telescopic origin controller for the Map Editor.
/// Tracks the active reference body along the <see cref="SolarSystem"/> parent tree (Star -> Planet -> Moon -> Sub-Moon -> ... -> Surface/Origin),
/// automatically rebasing as the camera zooms continuously across capture radii with 15% hysteresis.
/// </summary>
public sealed class TelescopicOriginController
{
    public const double DiveFactor = 0.85;
    public const double PullFactor = 1.15;
    public const double MinCaptureRadiusM = 250.0;
    public const double SurfaceThresholdFactor = 1.35;

    /// <summary>Currently focused celestial body ID, or null when at the System root.</summary>
    public string? ActiveBodyId { get; private set; }

    /// <summary>True when zoomed close enough to <see cref="ActiveBodyId"/> to be in Surface / Local Origin editing scale.</summary>
    public bool AtSurface { get; private set; }

    /// <summary>Full dynamic ancestor breadcrumb chain from outermost System root down to <see cref="ActiveBodyId"/> (and Surface).</summary>
    public string Breadcrumb { get; private set; } = "System";

    /// <summary>Cached world position of the active body on the previous tick for zero-drift tracking.</summary>
    public Vector3D<double>? ActiveBodyPosition { get; private set; }

    private Vector3D<double>[] _posByIdx = Array.Empty<Vector3D<double>>();
    private bool[] _hasPos = Array.Empty<bool>();
    private readonly List<string> _chain = new(16);

    /// <summary>Resets telescopic tracking (e.g. when loading a new map).</summary>
    public void Reset()
    {
        ActiveBodyId = null;
        AtSurface = false;
        ActiveBodyPosition = null;
        Breadcrumb = "System";
    }

    /// <summary>Forces focus onto a specific body ID (e.g. from a breadcrumb jump or menu action).</summary>
    public void SetActive(string? bodyId)
    {
        ActiveBodyId = bodyId;
        ActiveBodyPosition = null;
    }

    /// <summary>
    /// Evaluates the camera position against the recursive orbital hierarchy and automatically dives into
    /// child orbiters or pulls back out to parent orbiters with 15% hysteresis.
    /// Returns true if the active origin changed this frame.
    /// </summary>
    public bool Update(
        SolarBodySystem bodies,
        RailsSystem rails,
        in Vector3D<double> cameraPos,
        in Vector3D<double> focusPos,
        float viewDistance,
        out string? changedToBodyId)
    {
        changedToBodyId = null;
        if (!bodies.TrySky(out var system, out _, out _))
        {
            AtSurface = true;
            Breadcrumb = "Local Origin";
            return false;
        }

        var chart = rails.Chart(0, 0);
        if (chart.Count == 0)
        {
            AtSurface = true;
            Breadcrumb = "Local Origin";
            return false;
        }

        // Map body id -> (index in system, world position, radius in m)
        int n = system.Bodies.Count;
        if (_posByIdx.Length < n)
        {
            _posByIdx = new Vector3D<double>[n];
            _hasPos = new bool[n];
        }
        Array.Clear(_hasPos, 0, n);
        for (int c = 0; c < chart.Count; c++)
        {
            int idx = system.IndexOf(chart[c].Body.Id);
            if (idx >= 0 && idx < n)
            {
                _posByIdx[idx] = chart[c].At;
                _hasPos[idx] = true;
            }
        }

        string? prevBody = ActiveBodyId;
        int curIdx = ActiveBodyId != null ? system.IndexOf(ActiveBodyId) : -1;

        // 1. Pull-out check: if camera + view distance is well outside the active body's capture radius, pop up to parent.
        for (int guard = 0; guard < 16 && curIdx >= 0; guard++)
        {
            if (!_hasPos[curIdx]) { curIdx = system.Around(curIdx); continue; }
            double capR = CaptureRadiusOf(system, curIdx);
            double dist = (cameraPos - _posByIdx[curIdx]).Length;
            if (dist > capR * PullFactor && viewDistance > capR * PullFactor * 0.6)
                curIdx = system.Around(curIdx);
            else
                break;
        }

        // 2. Dive-in check: walk down into the nearest child (at any depth!) whose capture sphere encloses the camera/focus.
        for (int guard = 0; guard < 16; guard++)
        {
            int bestChild = -1;
            double bestDist = double.PositiveInfinity;
            for (int i = 0; i < n; i++)
            {
                if (!_hasPos[i] || system.Around(i) != curIdx) continue;
                double capR = CaptureRadiusOf(system, i);
                double dCam = (cameraPos - _posByIdx[i]).Length;
                double dFoc = (focusPos - _posByIdx[i]).Length;
                double d = Math.Min(dCam, dFoc);
                if (d < capR * DiveFactor && d < bestDist)
                {
                    bestDist = d;
                    bestChild = i;
                }
            }
            if (bestChild < 0) break;
            curIdx = bestChild;
        }

        ActiveBodyId = curIdx >= 0 ? system.Bodies[curIdx].Id : null;
        ActiveBodyPosition = curIdx >= 0 && _hasPos[curIdx] ? _posByIdx[curIdx] : null;

        if (curIdx >= 0 && _hasPos[curIdx])
        {
            double surfR = Math.Max(1.0, system.Bodies[curIdx].Radius * 1000.0);
            double dist = (cameraPos - _posByIdx[curIdx]).Length;
            AtSurface = dist <= surfR * SurfaceThresholdFactor || viewDistance < Math.Max(400.0, surfR * 0.35);
        }
        else
        {
            AtSurface = false;
        }

        // Build dynamic ancestor breadcrumb: System > Star > Planet > Moon > Sub-Moon [> Surface]
        _chain.Clear();
        for (int i = curIdx; i >= 0; i = system.Around(i))
            _chain.Add(system.Bodies[i].Id);
        _chain.Add("System");
        _chain.Reverse();
        if (AtSurface) _chain.Add(viewDistance < 60f ? "Local Origin" : "Surface");
        string nextCrumb = string.Join(" > ", _chain);
        if (nextCrumb != Breadcrumb) Breadcrumb = nextCrumb;

        if (ActiveBodyId != prevBody)
        {
            changedToBodyId = ActiveBodyId;
            return true;
        }
        return false;
    }

    private static double CaptureRadiusOf(SolarSystem system, int idx)
    {
        double bodyR = Math.Max(MinCaptureRadiusM, system.Bodies[idx].Radius * 1000.0 * 3.5);
        // If this body has children orbiting it, expand its capture sphere slightly to encompass its immediate sub-system.
        int parent = system.Around(idx);
        if (parent >= 0)
        {
            var orb = system.OrbitOf(idx);
            double semiMajor = orb.Position.Length;
            if (semiMajor > 1.0)
                bodyR = Math.Min(Math.Max(bodyR, semiMajor * 0.25), semiMajor * 0.45);
        }
        return Math.Max(MinCaptureRadiusM, bodyR);
    }
}
