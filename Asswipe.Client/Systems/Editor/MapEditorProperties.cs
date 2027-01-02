using System.Globalization;
using System.Numerics;
using Asswipe.Client.Systems.Spawning;
using Asswipe.Client.Systems.UI;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Editor;

/// <summary>The rows of the Map Editor's property table: every field of the selected object.</summary>
public sealed class MapEditorProperties(MapEditorSystem editor, PrototypeManager Proto, SolarBodySystem bodies)
{
    public static readonly (string Name, Vector4 Color)[] Palette =
    {
        ("Concrete", new(0.42f, 0.43f, 0.46f, 1f)), ("Stone", new(0.55f, 0.50f, 0.45f, 1f)), ("Steel", new(0.30f, 0.45f, 0.60f, 1f)),
        ("Wood", new(0.55f, 0.38f, 0.22f, 1f)), ("Rust", new(0.50f, 0.30f, 0.30f, 1f)), ("Dirt", new(0.36f, 0.33f, 0.30f, 1f)),
        ("Moss", new(0.30f, 0.45f, 0.28f, 1f)), ("White", new(0.85f, 0.85f, 0.85f, 1f)), ("Hazard", new(0.85f, 0.65f, 0.10f, 1f)),
    };

    private readonly List<PropertyTable.Row> _props = new();
    private readonly List<string> _characterProtos = new();
    private readonly List<string> _allProtos = new();

    public IReadOnlyList<PropertyTable.Row> Rows => _props;

    /// <summary>Reads again which prototypes there are.</summary>
    /// <param name="mapOnly">Says which aren't offered as props.</param>
    public void List(Func<string, bool> mapOnly)
    {
        _characterProtos.Clear();
        _allProtos.Clear();
        foreach (var id in Proto.EntityPrototypeIds.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
        {
            if (!mapOnly(id)) _allProtos.Add(id);
            if (Proto.TryGetEntityPrototype(id) is { } p && p.Components.Keys.Any(k => string.Equals(k, "CombatMovement", StringComparison.OrdinalIgnoreCase))) _characterProtos.Add(id);
        }
    }

    /// <summary>A row: typing sets it.</summary>
    private PropertyTable.Row Prop(string name, Func<string> show, Action<float>? number = null, Func<string, bool>? text = null) =>
        new(name, show, number, text);

    public void BuildOrbit(MapEntity settings, string id)
    {
        var solar = editor.Core.SystemRegistry.GetSystem<SolarSystemSystem>();
        var sky = Proto.Get<SkyPlaceComponent>(settings);
        if (solar.Find(sky) is not { } system) return;
        int index = system.IndexOf(id);
        if (index < 0) return;
        var ground = editor.Core.SystemRegistry.GetSystem<Asswipe.Shared.Systems.Ground.GroundSystem>();
        var orbit = new MapOrbitProperties(system, sky, settings, index, bodies, ground);
        _props.AddRange(orbit.Rows());
    }

    /// <summary>Lists the rows of an object. They read and write its entry of the map.</summary>
    public void Build(MapEntity? of, MapObjectKind? kind)
    {
        _props.Clear();
        if (of is not { } e) return;
        string F(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        void Vec(string name, Func<Vector3> get, Action<Vector3> set, float min = float.MinValue)
        {
            _props.Add(Prop(name + " X", () => F(get().X), v => set(get() with { X = MathF.Max(min, v) })));
            _props.Add(Prop(name + " Y", () => F(get().Y), v => set(get() with { Y = MathF.Max(min, v) })));
            _props.Add(Prop(name + " Z", () => F(get().Z), v => set(get() with { Z = MathF.Max(min, v) })));
        }
        float Num(float v, float lo, float hi) => Math.Clamp(v, lo, hi);
        Vector3 Euler() => Proto.GetEuler(e);
        void SetEuler(Vector3 v) => Proto.SetEuler(e, new Vector3(MapEditorSystem.Wrap(v.X), MapEditorSystem.Wrap(v.Y), MapEditorSystem.Wrap(v.Z)));
        void Yaw() => _props.Add(Prop("Yaw", () => F(Euler().Y), v => SetEuler(Euler() with { Y = v })));
        // An optional readable name; the uid is what identifies the entity.
        _props.Add(Prop("Name", () => MapEditorSystem.NameOf(e).Length == 0 ? "(none)" : MapEditorSystem.NameOf(e), null, t => { editor.SetName(e, t.Trim()); return true; }));
        bool anchored = (kind == MapObjectKind.Stamp && Proto.Get<LevelStampComponent>(e).On.Length > 0)
            || (kind == MapObjectKind.Spawn && !string.IsNullOrWhiteSpace(Proto.Get<SpawnPointComponent>(e).On))
            || kind == MapObjectKind.Settlement;
        if (!anchored) Vec("Position", () => editor.PositionOf(e), v => editor.SetPosition(e, v));

        switch (kind)
        {
            case MapObjectKind.Brush:
            {
                MapBrushComponent B() => Proto.Get<MapBrushComponent>(e);
                void Set(ComponentEdit<MapBrushComponent> edit) => Proto.Edit(e, edit);
                Vec("Size", () => B().Size, v => Set((ref MapBrushComponent b) => b.Size = v), 0.05f);
                Vec("Rotation", Euler, SetEuler);
                _props.Add(PropertyTable.Row.Of("Colour", () => Palette.FirstOrDefault(p => p.Color == B().Color).Name ?? "custom",
                    () => Palette.Select(p => p.Name).ToList(), name => Set((ref MapBrushComponent b) => b.Color = Palette.First(p => p.Name == name).Color)));
                void Channel(string name, Func<Vector4, float> get, Func<Vector4, float, Vector4> with)
                {
                    void Put(float v) { var color = with(B().Color, Num(v, 0f, 1f)); Set((ref MapBrushComponent b) => b.Color = color); }
                    _props.Add(Prop(name, () => F(get(B().Color)), Put));
                }
                Channel("Colour R", c => c.X, (c, v) => c with { X = v });
                Channel("Colour G", c => c.Y, (c, v) => c with { Y = v });
                Channel("Colour B", c => c.Z, (c, v) => c with { Z = v });
                Channel("Opacity", c => c.W, (c, v) => c with { W = v });
                _props.Add(PropertyTable.Row.Of("Tag", () => B().Tag, v => Set((ref MapBrushComponent b) => b.Tag = v)));
                _props.Add(PropertyTable.Row.Flag("Collide", () => B().Collide, v => Set((ref MapBrushComponent b) => b.Collide = v)));
                _props.Add(PropertyTable.Row.Flag("Visible", () => B().Visible, v => Set((ref MapBrushComponent b) => b.Visible = v)));
                break;
            }
            case MapObjectKind.Lane:
            {
                LaneTrackComponent L() => Proto.Get<LaneTrackComponent>(e);
                void Set(ComponentEdit<LaneTrackComponent> edit) => Proto.Edit(e, edit);
                void Count(int v) => Set((ref LaneTrackComponent l) => l.LaneCount = Math.Clamp(v, 1, 9));
                void Width(float v) => Set((ref LaneTrackComponent l) => l.LaneWidth = MathF.Max(0.4f, v));
                void Half(float v) => Set((ref LaneTrackComponent l) => l.HalfLength = MathF.Max(0f, v));
                Yaw();
                _props.Add(Prop("Lanes", () => L().LaneCount.ToString(), v => Count((int)MathF.Round(v))));
                _props.Add(Prop("Lane width", () => F(L().LaneWidth), Width));
                _props.Add(Prop("Half length", () => L().HalfLength <= 0 ? "endless" : F(L().HalfLength), Half));
                void End(string name, int side, Action<LaneEndMode> set) =>
                    _props.Add(new(name, () => editor.EndLabel(e, side), Choices: Enum.GetNames<LaneEndMode>, Choose: i => set(Enum.GetValues<LaneEndMode>()[i])));
                End("-X end", -1, v => Set((ref LaneTrackComponent l) => l.EndMin = v));
                End("+X end", +1, v => Set((ref LaneTrackComponent l) => l.EndMax = v));
                break;
            }
            case MapObjectKind.Zone:
                Vec("Half extents", () => Proto.Get<FreeRoamZoneComponent>(e).HalfExtents, v => Proto.Edit(e, (ref FreeRoamZoneComponent z) => z.HalfExtents = v), 0.5f);
                Yaw();
                break;
            case MapObjectKind.Spawn:
            {
                SpawnPointComponent S() => Proto.Get<SpawnPointComponent>(e);
                void Set(ComponentEdit<SpawnPointComponent> edit) => Proto.Edit(e, edit);
                void Team(int v) => Set((ref SpawnPointComponent s) => s.Team = Math.Clamp(v, 0, 8));
                string FD(double v, string fmt = "0.#####") => v.ToString(fmt, CultureInfo.InvariantCulture);

                var onList = bodies.Landable().ToList();
                const string stands = "(where it stands)";
                if (onList.Count > 0 || !string.IsNullOrWhiteSpace(S().On))
                {
                    _props.Add(PropertyTable.Row.Of("On", () => string.IsNullOrWhiteSpace(S().On) ? stands : S().On, () => onList.Prepend(stands).ToList(), v =>
                    {
                        string target = v == stands ? string.Empty : v;
                        if (target.Length > 0 && string.IsNullOrWhiteSpace(S().On))
                        {
                            // Auto-convert current Cartesian position onto the chosen planet's lat/lon if possible.
                            var curPos = editor.PositionOf(e).ToDouble();
                            if (bodies.TryCoordinates(curPos, out string hitBody, out double lat, out double lon, out _) && hitBody == target)
                                Set((ref SpawnPointComponent s) => { s.On = target; s.Latitude = Math.Round(lat, 6); s.Longitude = Math.Round(lon, 6); s.Height = 0.0; });
                            else
                                Set((ref SpawnPointComponent s) => { s.On = target; s.Height = 0.0; });
                        }
                        else Set((ref SpawnPointComponent s) => s.On = target);
                    }));
                }

                if (!string.IsNullOrWhiteSpace(S().On))
                {
                    _props.Add(Prop("Latitude", () => FD(S().Latitude), v => Set((ref SpawnPointComponent s) => s.Latitude = Math.Clamp(Math.Round(v, 6), -90.0, 90.0))));
                    _props.Add(Prop("Longitude", () => FD(S().Longitude), v => Set((ref SpawnPointComponent s) => s.Longitude = Math.Round(Math.IEEERemainder(v, 360.0), 6))));
                    _props.Add(Prop("Height", () => FD(S().Height, "0.###"), v => Set((ref SpawnPointComponent s) => s.Height = Math.Round(v, 3))));
                    _props.Add(Prop("Heading", () => FD(S().Heading, "0.##"), v => Set((ref SpawnPointComponent s) => s.Heading = (float)Math.IEEERemainder(v, 360.0))));
                }
                else
                {
                    Yaw();
                }

                _props.Add(PropertyTable.Row.Of("Kind", () => S().Kind, v => Set((ref SpawnPointComponent s) => s.Kind = v)));
                _props.Add(Prop("Team", () => S().Team.ToString(), v => Team((int)MathF.Round(v))));
                const string usual = "(default)";
                _props.Add(PropertyTable.Row.Of("Prototype", () => S().Prototype.Length == 0 ? usual : S().Prototype,
                    () => (S().Kind == SpawnKind.Item ? _allProtos : _characterProtos).Prepend(usual).ToList(),
                    v => Set((ref SpawnPointComponent s) => s.Prototype = v == usual ? string.Empty : v)));
                break;
            }
            case MapObjectKind.Stamp:
                Stamp(e);
                break;
            case MapObjectKind.Settlement:
            {
                SettlementComponent St() => Proto.Get<SettlementComponent>(e);
                void Set(ComponentEdit<SettlementComponent> edit) => Proto.Edit(e, edit);
                _props.Add(Prop("On", () => string.IsNullOrWhiteSpace(St().On) ? "(flat map)" : St().On));
                if (SettlementPlacement.TryMiddle(St(), out _))
                {
                    (double Latitude, double Longitude) Middle() => SettlementPlacement.TryMiddle(St(), out var way) ? Asswipe.Shared.Data.Space.SolarSystem.Coordinates(way) : default;
                    void Put(double latitude, double longitude) => Set((ref SettlementComponent s) => SettlementPlacement.MoveTo(ref s, SettlementPlacement.Direction(Math.Clamp(latitude, -89.0, 89.0), longitude)));
                    _props.Add(Prop("Latitude", () => Middle().Latitude.ToString("0.#####", CultureInfo.InvariantCulture), v => Put(v, Middle().Longitude)));
                    _props.Add(Prop("Longitude", () => Middle().Longitude.ToString("0.#####", CultureInfo.InvariantCulture), v => Put(Middle().Latitude, v)));
                }
                _props.Add(PropertyTable.Row.Of("Style", () => St().Style, v => Set((ref SettlementComponent s) =>
                {
                    s.Style = v;
                    s.RoadClass = v == SettlementStyle.Village ? SettlementRoadClass.Dirt
                        : v == SettlementStyle.Town ? SettlementRoadClass.Cobble : SettlementRoadClass.Asphalt;
                    s.RoadWidth = v == SettlementStyle.Village ? 5.5f : v == SettlementStyle.Town ? 7.0f : 9.5f;
                })));
                _props.Add(PropertyTable.Row.Of("Road", () => St().RoadClass, v => Set((ref SettlementComponent s) => s.RoadClass = v)));
                _props.Add(Prop("Road width", () => F(St().RoadWidth), v => Set((ref SettlementComponent s) => s.RoadWidth = Math.Clamp(v, 3f, 18f))));
                _props.Add(Prop("Density", () => F(St().Density), v => Set((ref SettlementComponent s) => s.Density = Math.Clamp(v, 0.1f, 1.0f))));
                _props.Add(Prop("Seed", () => St().Seed.ToString(), v => Set((ref SettlementComponent s) => s.Seed = (int)MathF.Round(v))));
                _props.Add(PropertyTable.Row.Flag("Auto route", () => St().AutoRoute, v => Set((ref SettlementComponent s) => s.AutoRoute = v)));
                _props.Add(Prop("Road graph", () => $"{St().Nodes?.Count ?? 0} nodes, {St().Edges?.Count ?? 0} roads"));
                _props.Add(Prop("Generated", () => editor.SettlementSummary(e)));
                _props.Add(Prop("Picked lot", () => editor.SelectedLotSummary()));
                break;
            }
            case MapObjectKind.Prop:
            {
                Vector3 Scale() => Proto.Get<TransformComponent>(e).Scale;
                void SetScale(Vector3 v) => Proto.Edit(e, (ref TransformComponent t) => t.Scale = v);
                Vec("Rotation", Euler, SetEuler);
                _props.Add(Prop("Scale", () => F(Scale().X), v => SetScale(new Vector3(MathF.Max(0.05f, v)))));
                Vec("Scale", Scale, SetScale, 0.05f);
                _props.Add(PropertyTable.Row.Of("Prototype", () => e.Proto, () => _allProtos, v => e.Proto = v));
                break;
            }
        }
    }

    private void Stamp(MapEntity e)
    {
        LevelStampComponent S() => Proto.Get<LevelStampComponent>(e);
        void Set(ComponentEdit<LevelStampComponent> edit) => Proto.Edit(e, edit);
        string F(double v, string fmt = "0.###") => Math.Round(v, 5).ToString(fmt, CultureInfo.InvariantCulture);
        void Row(string name, Func<double> get, Action<double> set, string fmt = "0.###") => _props.Add(Prop(name, () => F(get(), fmt), v => set(v)));
        float Around(double v) => (float)Math.Round(Math.IEEERemainder(v, 360.0), 3);

        var levels = MapFiles.ListStampables().Where(f => f.Valid && !f.Id.Equals(editor.MapId, StringComparison.OrdinalIgnoreCase)).Select(f => f.Id).ToList();
        _props.Add(PropertyTable.Row.Of("Level", () => S().Level, () => levels, v => Set((ref LevelStampComponent s) => s.Level = v)));
        var on = bodies.AllBodies().ToList();
        const string stands = "(where it stands)";
        _props.Add(PropertyTable.Row.Of("On", () => S().On.Length == 0 ? stands : S().On, () => on.Prepend(stands).ToList(),
            v => Set((ref LevelStampComponent s) => s.On = v == stands ? string.Empty : v)));
        if (S().On.Length > 0)
        {
            Row("Latitude", () => S().Latitude, v => Set((ref LevelStampComponent s) => s.Latitude = Math.Clamp(Math.Round(v, 6), -90.0, 90.0)), "0.#####");
            Row("Longitude", () => S().Longitude, v => Set((ref LevelStampComponent s) => s.Longitude = Math.Round(Math.IEEERemainder(v, 360.0), 6)), "0.#####");
            Row("Height", () => S().Height, v => Set((ref LevelStampComponent s) => s.Height = Math.Round(v, 3)));
        }
        Row("Heading", () => S().Heading, v => Set((ref LevelStampComponent s) => s.Heading = Around(v)), "0.##");
        Row("Tilt up", () => S().Pitch, v => Set((ref LevelStampComponent s) => s.Pitch = Around(v)), "0.##");
        Row("Tilt over", () => S().Roll, v => Set((ref LevelStampComponent s) => s.Roll = Around(v)), "0.##");
        Row("Speed east", () => S().Velocity.X, v => Set((ref LevelStampComponent s) => s.Velocity.X = MathF.Round((float)v, 3)), "0.###");
        Row("Speed up", () => S().Velocity.Y, v => Set((ref LevelStampComponent s) => s.Velocity.Y = MathF.Round((float)v, 3)), "0.###");
        Row("Speed north", () => S().Velocity.Z, v => Set((ref LevelStampComponent s) => s.Velocity.Z = MathF.Round((float)v, 3)), "0.###");

        // Live orbital telemetry (read-only status rows).
        var stamps = editor.Core.SystemRegistry.GetSystem<EditorStampSystem>();
        if (stamps != null && stamps.TryTelemetry(e, out var tel))
        {
            string mode = tel.Crashes ? "IMPACT! (too low)"
                : tel.Escapes ? "Escape trajectory"
                : tel.Eccentricity < 0.02 ? "Circular orbit"
                : $"Elliptical (e={tel.Eccentricity:0.00})";
            _props.Add(Prop("Orbit", () => mode));
            _props.Add(Prop("Periapsis (Pe)", () => StampForm.Metres(tel.LowMeters) + (tel.Crashes ? " !" : "")));
            _props.Add(Prop("Apoapsis (Ap)", () => StampForm.Metres(tel.HighMeters)));
            _props.Add(Prop("Period", () => double.IsFinite(tel.PeriodSeconds)
                ? (tel.PeriodSeconds >= 3600 ? $"{tel.PeriodSeconds / 3600.0:0.##} h" : $"{tel.PeriodSeconds / 60.0:0.#} min")
                : "unbound"));
            _props.Add(Prop("Inclination", () => $"{tel.InclinationDegrees:0.#} deg  ({tel.SpeedMetersPerSec:0.#} m/s)"));
        }
        else if (S().On.Length > 0)
        {
            _props.Add(Prop("Orbit", () => "Surface locked"));
        }
    }
}
