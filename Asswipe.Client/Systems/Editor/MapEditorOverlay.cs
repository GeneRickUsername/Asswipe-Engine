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

/// <summary>Draws what a map has besides its boxes over the 3D view: the grid, lanes, zones, spawns, props, stamped levels and orbits.</summary>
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
    private static readonly Vector4 StampColor = new(0.4f, 0.75f, 1f, 0.7f);
    private static readonly Vector4 RulerColor = new(1f, 0.9f, 0.3f, 1f);
    private static readonly Vector4 OrbitColor = new(0.6f, 0.65f, 0.8f, 0.6f);
    private static readonly Vector4 ActiveOrbitColor = new(0.45f, 0.85f, 1.0f, 0.9f);
    private static readonly Vector4 DistantOrbitColor = new(0.45f, 0.5f, 0.65f, 0.28f);
    private static readonly Vector4 GridColor = new(1f, 1f, 1f, 0.16f);

    private readonly RailsSystem _rails = editor.Core.SystemRegistry.GetSystem<RailsSystem>();
    private readonly SolarBodySystem _bodies = editor.Core.SystemRegistry.GetSystem<SolarBodySystem>();

    /// <summary>Draws it all onto a widget that fills the screen.</summary>
    public void Draw(Entity canvas, IEnumerable<MapEntity> objects, int selected, MapRuler ruler)
    {
        if (!canvas.IsAlive()) return;
        view.BeginDots(canvas);

        DrawGrid(canvas);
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
                    var color = sel ? SelectColor : Proto.Get<SpawnPointComponent>(e).Kind switch { SpawnKind.Enemy => EnemySpawnColor, SpawnKind.Item => ItemSpawnColor, _ => PlayerSpawnColor };
                    Vector3 f = Vector3.Transform(Vector3.UnitZ, rot);
                    view.Line(canvas, position.ToDouble(), (position + Vector3.UnitY * 1.8f).ToDouble(), color, 8, 4f);
                    view.Line(canvas, (position + Vector3.UnitY * 0.1f).ToDouble(), (position + Vector3.UnitY * 0.1f + f * 1.2f).ToDouble(), color, 6, 3f);
                    view.Dot(canvas, position.ToDouble(), color, 10f);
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
                    if (editor.ShowOrbits && stamps.TryWhere(e, out var marker, out _, out _) && stamps.Visible(e, editor.EyePosition, marker))
                        view.Pen.Point(marker, sel ? SelectColor : StampColor, sel ? 14f : 10f);
                    if (stamps.TryWhere(e, out var at, out var turn, out var hull)) StampOutlineSystem.DrawBox(view.Pen, at, turn, hull, sel ? SelectColor : stamps.Refused(e) ? BlockEndColor : StampColor, sel ? 2.5f : 1.5f);
                    else view.Dot(canvas, position.ToDouble(), BlockEndColor, 10f);
                    if (stamps.TryNow(e, out var now, out var nowTurned, out var nowHull)) StampOutlineSystem.DrawBox(view.Pen, now, nowTurned, nowHull, StampColor);
                    if (sel && stamps.Path(e) is { Count: > 0 } path) for (int i = 1; i < path.Count; i++) view.Pen.Line(path[i - 1], path[i], StampColor);
                    break;
                case MapObjectKind.Brush when sel:
                    Box(canvas, position, rot, Proto.Get<MapBrushComponent>(e).Size * 0.5f + new Vector3(0.02f), SelectColor, 3f);
                    break;
            }
        }

        if (editor.TryGizmoTarget(out var gp, out var gr, out _)) editor.Gizmo.Draw(view.Pen, gp.ToDouble(), gr, editor.EyePosition);

        view.EndDots();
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

    /// <summary>A grid around what is looked at, wider the further out the view is: a line every few steps.</summary>
    private void DrawGrid(Entity canvas)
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
        bool hasSystem = _bodies.TrySky(out var system, out _, out _);
        int activeIdx = hasSystem && activeId != null ? system.IndexOf(activeId) : -1;

        foreach (var (body, at, path) in _rails.Chart(0, OrbitPoints))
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
