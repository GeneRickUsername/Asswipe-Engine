using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Spawning;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>Draws what a map has besides its boxes over the 3D view: the smart grid/graticule, lanes, zones, spawns, props, stamped levels, orbits, Pe/Ap, and placement ghosts.</summary>
public sealed class MapEditorOverlay(MapEditorSystem editor, PrototypeManager Proto, EditorViewport view, EditorStampSystem stamps)
{
    /// <summary>Zoomed out further than this (m), the ways of planets and moons are drawn.</summary>
    internal const float SkyFrom = 2000f;
    private const int OrbitPoints = 96;

    private static readonly Vector4 LaneColor = new(1.0f, 0.78f, 0.25f, 0.9f);
    private static readonly Vector4 ZoneColor = new(0.3f, 0.9f, 0.5f, 0.85f);
    private static readonly Vector4 BlockEndColor = new(1f, 0.35f, 0.3f, 0.95f);
    private static readonly Vector4 ArenaEndColor = new(0.4f, 1f, 0.45f, 0.95f);
    private static readonly Vector4 PlayerSpawnColor = new(0.35f, 0.75f, 1.0f, 1f);
    private static readonly Vector4 EnemySpawnColor = new(1.0f, 0.3f, 0.25f, 1f);
    private static readonly Vector4 ItemSpawnColor = new(0.9f, 0.9f, 0.3f, 1f);
    private static readonly Vector4 PropColor = new(0.85f, 0.55f, 1.0f, 1f);
    private static readonly Vector4 SelectColor = new(1f, 1f, 1f, 1f);
    private static readonly Vector4 StampColor = new(0.4f, 0.75f, 1f, 0.75f);
    private static readonly Vector4 StampOrbitDim = new(0.4f, 0.75f, 1f, 0.35f);
    private static readonly Vector4 RulerColor = new(1f, 0.9f, 0.3f, 1f);
    private static readonly Vector4 OrbitColor = new(0.6f, 0.65f, 0.8f, 0.6f);
    private static readonly Vector4 ActiveOrbitColor = new(0.45f, 0.85f, 1.0f, 0.95f);
    private static readonly Vector4 DistantOrbitColor = new(0.45f, 0.5f, 0.65f, 0.28f);
    private static readonly Vector4 GridColor = new(1f, 1f, 1f, 0.16f);
    private static readonly Vector4 GraticuleColor = new(0.55f, 0.80f, 1.0f, 0.18f);
    private static readonly Vector4 EquatorColor = new(0.45f, 0.92f, 0.88f, 0.36f);
    private static readonly Vector4 PeriapsisColor = new(0.35f, 1.0f, 0.55f, 0.98f);
    private static readonly Vector4 ApoapsisColor = new(1.0f, 0.78f, 0.25f, 0.98f);
    private static readonly Vector4 VelHandleColor = new(1.0f, 0.62f, 0.18f, 0.98f);
    private static readonly Vector4 VelHandleHot = new(1.0f, 0.92f, 0.30f, 1.0f);

    private readonly RailsSystem _rails = editor.Core.SystemRegistry.GetSystem<RailsSystem>();
    private readonly SolarBodySystem _bodies = editor.Core.SystemRegistry.GetSystem<SolarBodySystem>();
    private List<(Asswipe.Shared.Prototypes.Space.SkyBody Body, Vector3D<double> At, List<Vector3D<double>> Path)>? _cachedChart;
    private double _cachedChartSkyTime = double.NaN;
    private object? _cachedChartSystem;

    /// <summary>Draws it all onto a widget that fills the screen.</summary>
    public void Draw(Entity canvas, IEnumerable<MapEntity> objects, int selected, MapRuler ruler)
    {
        if (!canvas.IsAlive()) return;
        view.BeginDots(canvas);

        editor.GroundView.Draw(view.Pen, editor.GlobeView, view, editor.EyePosition, editor.Sites.Wish);
        DrawSmartGrid(canvas);
        if (editor.ShowOrbits) DrawSky();
        if (ruler.From is { } from)
        {
            view.Dot(canvas, from, RulerColor, 8f);
            if (ruler.To is { } to) { view.Dot(canvas, to, RulerColor, 8f); view.Line(canvas, from, to, RulerColor, 1, 3f); }
        }

        foreach (var e in objects)
        {
            bool sel = e.Uid == selected;
            var kind = editor.KindOf(e);
            Vector3 position = editor.PositionOf(e);
            var rot = MapMath.Euler(Proto.GetEuler(e));
            switch (kind)
            {
                case MapObjectKind.Lane:
                {
                    var l = Proto.Get<LaneTrackComponent>(e);
                    Vector3 along = Vector3.Transform(Vector3.UnitX, rot), across = Vector3.Transform(Vector3.UnitZ, rot);
                    float half = l.HalfLength > 0 ? l.HalfLength : 20f;
                    for (int lane = 0; lane < l.LaneCount; lane++)
                    {
                        float off = (lane - (l.LaneCount - 1) * 0.5f) * l.LaneWidth;
                        Vector3 c = position + across * off + Vector3.UnitY * 0.05f;
                        view.Line(canvas, (c - along * half).ToDouble(), (c + along * half).ToDouble(), sel ? SelectColor : LaneColor, (int)Math.Clamp(half * 2, 8, 60), sel ? 3f : 2f);
                    }
                    view.Dot(canvas, position.ToDouble(), sel ? SelectColor : LaneColor, 9f);
                    if (l.HalfLength <= 0) break;
                    float width = l.LaneCount * l.LaneWidth * 0.5f;
                    foreach (int side in new[] { -1, 1 })
                    {
                        Vector3 c = position + along * (half * side) + Vector3.UnitY * 0.05f;
                        bool arena = editor.ResolvedEnd(e, side) == LaneEndMode.Arena;
                        var end = arena ? ArenaEndColor : BlockEndColor;
                        view.Line(canvas, (c - across * width).ToDouble(), (c + across * width).ToDouble(), end, 12, 3f);
                        if (arena) view.Line(canvas, c.ToDouble(), (c + along * (side * 1.5f)).ToDouble(), end, 6, 2f);
                    }
                    break;
                }
                case MapObjectKind.Zone:
                    Box(canvas, position, rot, Proto.Get<FreeRoamZoneComponent>(e).HalfExtents, sel ? SelectColor : ZoneColor, sel ? 3f : 2f);
                    view.Dot(canvas, position.ToDouble(), sel ? SelectColor : ZoneColor, 9f);
                    break;
                case MapObjectKind.Spawn:
                {
                    var sp = Proto.Get<SpawnPointComponent>(e);
                    var color = sel ? SelectColor : sp.Kind switch { SpawnKind.Enemy => EnemySpawnColor, SpawnKind.Item => ItemSpawnColor, _ => PlayerSpawnColor };
                    var spawnPos = position.ToDouble();
                    var spawnRot = rot;
                    if (editor.TrySpawnPose(e, out var pAt, out var pTurn)) (spawnPos, spawnRot) = (pAt, pTurn);
                    Vector3 up = Vector3.Transform(Vector3.UnitY, spawnRot);
                    Vector3 f = Vector3.Transform(Vector3.UnitZ, spawnRot);
                    float scale = editor.ShowOrbits ? MathF.Max(1.8f, view.Distance * 0.015f) : 1.8f;
                    if (editor.GlobeView.Over && editor.GlobeView.Globe.Hides(editor.EyePosition, spawnPos)) break;
                    view.Line(canvas, spawnPos, spawnPos + (up * scale).ToDouble(), color, 1, sel ? 3.2f : 2.4f);
                    view.Line(canvas, spawnPos + (up * (scale * 0.08f)).ToDouble(), spawnPos + (up * (scale * 0.08f) + f * (scale * 0.7f)).ToDouble(), color, 1, 2.2f);
                    view.Pen.Point(spawnPos, color, sel ? 13f : 9f);
                    break;
                }
                case MapObjectKind.Prop:
                {
                    var color = sel ? SelectColor : PropColor;
                    var transform = Proto.Get<TransformComponent>(e);
                    var x = Vector3.Transform(Vector3.UnitX * (transform.Scale.X * 0.5f), rot).ToDouble();
                    var z = Vector3.Transform(Vector3.UnitZ * (transform.Scale.Z * 0.5f), rot).ToDouble();
                    view.Line(canvas, transform.Position - x, transform.Position + x, color, 4, 3f);
                    view.Line(canvas, transform.Position - z, transform.Position + z, color, 4, 3f);
                    view.Dot(canvas, transform.Position, color, 8f);
                    break;
                }
                case MapObjectKind.Stamp:
                {
                    bool refused = stamps.Refused(e);
                    bool hasTel = stamps.TryTelemetry(e, out var tel);
                    if (stamps.TryWhere(e, out var at, out var turn, out var hull))
                    {
                        if (editor.ShowOrbits && stamps.Visible(e, editor.EyePosition, at))
                            view.Pen.Point(at, sel ? SelectColor : refused ? BlockEndColor : StampColor, sel ? 14f : 10f);
                        StampOutlineSystem.DrawBox(view.Pen, at, turn, hull, sel ? SelectColor : refused ? BlockEndColor : StampColor, sel ? 2.5f : 1.5f);
                    }
                    else view.Dot(canvas, position.ToDouble(), BlockEndColor, 10f);
                    if (stamps.TryNow(e, out var now, out var nowTurned, out var nowHull))
                        StampOutlineSystem.DrawBox(view.Pen, now, nowTurned, nowHull, StampColor);

                    bool drawPath = sel || (editor.ShowOrbits && editor.ShowAllOrbits);
                    if (drawPath && stamps.Path(e) is { Count: > 1 } path)
                    {
                        var pathColor = hasTel && tel.Crashes ? BlockEndColor
                            : hasTel && tel.Escapes ? LaneColor
                            : sel ? ActiveOrbitColor : StampOrbitDim;
                        float thickness = sel ? 2.4f : 1.2f;
                        for (int i = 1; i < path.Count; i++)
                            view.Pen.Line(path[i - 1], path[i], pathColor, thickness);

                        // Direction chevrons + Pe / Ap markers + 3D velocity maneuver handle on selected orbiting stamp.
                        if (sel && hasTel)
                        {
                            DrawChevrons(path, pathColor);
                            DrawDiamond(tel.Periapsis, PeriapsisColor, 8f);
                            if (!tel.Escapes) DrawDiamond(tel.Apoapsis, ApoapsisColor, 8f);
                            if (editor.TryOrbitVelocityHandle(out var velFrom, out var velTip, out bool velHot))
                            {
                                float head = MathF.Max(1.0f, (float)(velTip - velFrom).Length * 0.16f);
                                view.Pen.Arrow(velFrom, velTip, velHot ? VelHandleHot : VelHandleColor, velHot ? 3.5f : 2.5f, head);
                                DrawDiamond(velTip, velHot ? VelHandleHot : VelHandleColor, velHot ? 10f : 7.5f);
                            }
                        }
                    }
                    break;
                }
                case MapObjectKind.Brush when sel:
                    Box(canvas, position, rot, Proto.Get<MapBrushComponent>(e).Size * 0.5f + new Vector3(0.02f), SelectColor, 3f);
                    break;
                case MapObjectKind.Settlement:
                    editor.DrawSettlementOverlay(view.Pen, e, sel);
                    break;
            }
        }

        editor.DrawPlacementPreview(view.Pen);

        if (editor.ActivePlaceTool == MapPlaceTool.None && editor.Handles && editor.TryGizmoTarget(out var gp, out var gr, out _))
            editor.Gizmo.Draw(view.Pen, gp.ToDouble(), gr, editor.EyePosition);

        view.EndDots();
    }

    private void DrawChevrons(IReadOnlyList<Vector3D<double>> path, Vector4 color)
    {
        if (path.Count < 8) return;
        int step = Math.Max(8, path.Count / 6);
        for (int i = step; i < path.Count - 2; i += step)
        {
            var a = path[i - 1];
            var b = path[i];
            var seg = (b - a).ToFloat();
            float len = seg.Length();
            if (len < 1e-3f) continue;
            view.Pen.Arrow(a, b, color, 2.0f, MathF.Min(len * 0.85f, MathF.Max(4f, view.Distance * 0.014f)));
        }
    }

    private void DrawDiamond(Vector3D<double> world, Vector4 color, float radiusPx)
    {
        if (!view.Pen.TryProject(world, out var s)) return;
        // Draw crisp cross-diamond via 4 short lines around the projected screen point + center dot.
        view.Pen.Point(world, color, radiusPx);
        var toEye = (editor.EyePosition - world).ToFloat();
        float dist = toEye.Length();
        if (dist < 1e-3f) return;
        Vector3 n = toEye / dist;
        Vector3 u = Vector3.Normalize(Vector3.Cross(n, MathF.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        Vector3 v = Vector3.Cross(n, u);
        float wSize = dist * 2f * 0.4142f * (radiusPx / MathF.Max(400f, Asswipe.Client.Engine.Input.FramebufferSize.Y));
        var p0 = world + (u * wSize).ToDouble();
        var p1 = world + (v * wSize).ToDouble();
        var p2 = world - (u * wSize).ToDouble();
        var p3 = world - (v * wSize).ToDouble();
        view.Pen.Line(p0, p1, color, 2.2f);
        view.Pen.Line(p1, p2, color, 2.2f);
        view.Pen.Line(p2, p3, color, 2.2f);
        view.Pen.Line(p3, p0, color, 2.2f);
    }

    private void Box(Entity canvas, Vector3 center, Quaternion rotation, Vector3 half, Vector4 color, float size)
    {
        Vector3 Corner(int i) => center + Vector3.Transform(new Vector3((i & 1) != 0 ? half.X : -half.X, (i & 2) != 0 ? half.Y : -half.Y, (i & 4) != 0 ? half.Z : -half.Z), rotation);
        for (int i = 0; i < 8; i++)
            for (int bit = 1; bit <= 4; bit <<= 1)
            {
                int j = i | bit;
                if (j == i) continue;
                float len = Vector3.Distance(Corner(i), Corner(j));
                view.Line(canvas, Corner(i).ToDouble(), Corner(j).ToDouble(), color, (int)Math.Clamp(len * 2f, 2, 40), size);
            }
    }

    /// <summary>
    /// Context-aware reference grid:
    /// - Close to surface / flat maps: local Cartesian grid at Y = 0.02.
    /// - Planet / orbital scale around a body: subtle spherical latitude/longitude graticule (equator + meridians).
    /// - Wide solar-system scale: clean empty space (no flat grid slicing across planets or stars).
    /// </summary>
    private void DrawSmartGrid(Entity canvas)
    {
        if (editor.Work.On) { editor.Work.Draw(view.Pen, view, editor.Grid); return; }
        bool hasSky = _bodies.TrySky(out var system, out _, out _);
        if (!hasSky || (!editor.ShowOrbits && view.Distance < 500f))
        {
            DrawCartesianGrid(canvas);
            return;
        }

        // In Planet view or while placing on a planet, draw a clean spherical lat/lon graticule on the active body.
        string? bodyId = editor.ActiveBodyForTools();
        if (string.IsNullOrEmpty(bodyId)) return;
        if (!_bodies.TryBodyPoseInSpace0(bodyId, out var centre, out var rot, out double rBody, out double maxElev)) return;
        // Skip graticule if zoomed way out at system scale where the body is tiny on screen.
        double camDist = (editor.EyePosition - centre).Length;
        if (camDist > rBody * 14.0 || rBody < 50.0) return;

        double r = rBody + maxElev * 0.45 + Math.Max(4.0, rBody * 0.004);
        Vector3 axX = Vector3.Normalize(Vector3D.Transform(Vector3D<double>.UnitX, rot).ToFloat());
        Vector3 axY = Vector3.Normalize(Vector3D.Transform(Vector3D<double>.UnitY, rot).ToFloat());
        Vector3 axZ = Vector3.Normalize(Vector3D.Transform(Vector3D<double>.UnitZ, rot).ToFloat());

        // Equator (prominent cyan-teal ring)
        view.Pen.Circle(centre, axX, axZ, (float)r, EquatorColor, 48, 1.8f);
        // Latitude parallels at +/-30 and +/-60 degrees
        foreach (double deg in new[] { -60.0, -30.0, 30.0, 60.0 })
        {
            double rad = deg * (Math.PI / 180.0);
            var ringCentre = centre + (axY * (float)(r * Math.Sin(rad))).ToDouble();
            float ringR = (float)(r * Math.Cos(rad));
            view.Pen.Circle(ringCentre, axX, axZ, ringR, GraticuleColor, 36, 1.1f);
        }
        // 6 great-circle meridians (every 30 deg longitude)
        for (int k = 0; k < 6; k++)
        {
            float a = k * MathF.PI / 6f;
            Vector3 horiz = axX * MathF.Cos(a) + axZ * MathF.Sin(a);
            view.Pen.Circle(centre, horiz, axY, (float)r, k == 0 ? EquatorColor : GraticuleColor, 36, k == 0 ? 1.5f : 1.0f);
        }
    }

    private void DrawCartesianGrid(Entity canvas)
    {
        var focus = view.Focus;
        double step = Math.Max(1.0, editor.Grid * 4.0);
        while (step * 30.0 < view.Distance) step *= 10.0;
        double cx = Math.Round(focus.X / step) * step, cz = Math.Round(focus.Z / step) * step;
        for (int k = -6; k <= 6; k++)
        {
            view.Line(canvas, new Vector3D<double>(cx + k * step, 0.02, cz - 6 * step), new Vector3D<double>(cx + k * step, 0.02, cz + 6 * step), GridColor, 1, 2f);
            view.Line(canvas, new Vector3D<double>(cx - 6 * step, 0.02, cz + k * step), new Vector3D<double>(cx + 6 * step, 0.02, cz + k * step), GridColor, 1, 2f);
        }
    }

    private void DrawSky()
    {
        string? activeId = editor.Telescopic.ActiveBodyId;
        bool hasSystem = _bodies.TrySky(out var system, out double skyTime, out _);
        int activeIdx = hasSystem && activeId != null ? system.IndexOf(activeId) : -1;

        if (_cachedChart == null || !ReferenceEquals(_cachedChartSystem, system) || double.IsNaN(_cachedChartSkyTime) || Math.Abs(skyTime - _cachedChartSkyTime) > 0.25)
        {
            _cachedChart = _rails.Chart(0, OrbitPoints);
            _cachedChartSystem = system;
            _cachedChartSkyTime = skyTime;
        }

        foreach (var (body, at, path) in _cachedChart)
        {
            bool selected = editor.SelectedBody == body.Id;
            bool isActive = activeId == body.Id;
            bool isDirectChild = hasSystem && activeIdx >= 0 && system.IndexOf(body.Id) is var bIdx && bIdx >= 0 && system.Around(bIdx) == activeIdx;
            var color = selected ? SelectColor : isActive ? ActiveOrbitColor : body.Star ? RulerColor : isDirectChild ? OrbitColor : DistantOrbitColor;
            var pathColor = selected || isActive ? ActiveOrbitColor : isDirectChild || activeIdx < 0 ? OrbitColor : DistantOrbitColor;
            view.Pen.Point(at, color, selected || isActive ? 14f : 9f);
            // The apparent rim lies on the circle where the eye's rays graze the sphere.
            var delta = at - editor.EyePosition;
            double radius = body.Radius * 1000, distance = delta.Length;
            if (distance > radius)
            {
                var axis = (delta / distance).ToFloat();
                var right = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.95f ? Vector3.UnitY : Vector3.UnitX));
                double ratio = radius / distance;
                var centre = at - delta * (ratio * ratio);
                view.Pen.Circle(centre, right, Vector3.Cross(axis, right), (float)(radius * Math.Sqrt(1 - ratio * ratio)), color, 64);
            }
            for (int i = 1; i < path.Count; i++) view.Pen.Line(path[i - 1], path[i], pathColor, isActive || isDirectChild ? 2f : 1.2f);
        }
    }
}
