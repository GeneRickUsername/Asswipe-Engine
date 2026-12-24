using System.Globalization;
using System.Numerics;
using Asswipe.Client.Systems.UI;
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

    /// <summary>A row: the arrows step it (x10 with the coarse step), typing sets it.</summary>
    private PropertyTable.Row Prop(string name, Func<string> show, Action<int> step, Action<float>? number = null, Func<string, bool>? text = null) =>
        new(name, show, s => step(s * (editor.Coarse ? 10 : 1)), number, text);

    public void BuildOrbit(MapEntity settings, string id)
    {
        var solar = editor.Core.SystemRegistry.GetSystem<SolarSystemSystem>();
        var sky = Proto.Get<SkyPlaceComponent>(settings);
        if (solar.Find(sky) is not { } system) return;
        int index = system.IndexOf(id);
        if (index < 0) return;
        var orbit = new MapOrbitProperties(system, sky, settings, index);
        _props.AddRange(orbit.Rows(() => editor.Coarse ? 10 : 1));
    }

    private static LaneEndMode NextEnd(LaneEndMode m, float step) => (LaneEndMode)(((int)m + (step >= 0 ? 1 : 2)) % 3);

    /// <summary>Lists the rows of an object. They read and write its entry of the map.</summary>
    public void Build(MapEntity? of, MapObjectKind? kind)
    {
        _props.Clear();
        if (of is not { } e) return;
        float g() => editor.Grid;
        string F(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        void Vec(string name, Func<Vector3> get, Action<Vector3> set, Func<float> unit, float min = float.MinValue)
        {
            _props.Add(Prop(name + " X", () => F(get().X), s => set(get() with { X = MathF.Max(min, get().X + s * unit()) }), v => set(get() with { X = MathF.Max(min, v) })));
            _props.Add(Prop(name + " Y", () => F(get().Y), s => set(get() with { Y = MathF.Max(min, get().Y + s * unit()) }), v => set(get() with { Y = MathF.Max(min, v) })));
            _props.Add(Prop(name + " Z", () => F(get().Z), s => set(get() with { Z = MathF.Max(min, get().Z + s * unit()) }), v => set(get() with { Z = MathF.Max(min, v) })));
        }
        float Num(float v, float lo, float hi) => Math.Clamp(v, lo, hi);
        Vector3 Euler() => Proto.GetEuler(e);
        void SetEuler(Vector3 v) => Proto.SetEuler(e, new Vector3(MapEditorSystem.Wrap(v.X), MapEditorSystem.Wrap(v.Y), MapEditorSystem.Wrap(v.Z)));
        void Yaw(float unit) => _props.Add(Prop("Yaw", () => F(Euler().Y), s => SetEuler(Euler() with { Y = Euler().Y + s * unit }), v => SetEuler(Euler() with { Y = v })));
        bool Known(string typed, Action<string> set)
        {
            var hit = _allProtos.FirstOrDefault(x => string.Equals(x, typed, StringComparison.OrdinalIgnoreCase));
            if (hit == null) return false;
            set(hit);
            return true;
        }

        // An optional readable name; the uid is what identifies the entity.
        _props.Add(Prop("Name", () => MapEditorSystem.NameOf(e).Length == 0 ? "(none)" : MapEditorSystem.NameOf(e), _ => { }, null, t => { editor.SetName(e, t.Trim()); return true; }));
        if (kind != MapObjectKind.Stamp || Proto.Get<LevelStampComponent>(e).On.Length == 0) Vec("Position", () => editor.PositionOf(e), v => editor.SetPosition(e, v), g);

        switch (kind)
        {
            case MapObjectKind.Brush:
            {
                MapBrushComponent B() => Proto.Get<MapBrushComponent>(e);
                void Set(ComponentEdit<MapBrushComponent> edit) => Proto.Edit(e, edit);
                Vec("Size", () => B().Size, v => Set((ref MapBrushComponent b) => b.Size = v), g, 0.05f);
                Vec("Rotation", Euler, SetEuler, () => 5f);
                _props.Add(Prop("Colour", () => Palette.FirstOrDefault(p => p.Color == B().Color).Name ?? "custom", s =>
                {
                    int at = Array.FindIndex(Palette, p => p.Color == B().Color);
                    var next = Palette[((at < 0 ? 0 : at) + Math.Sign(s) + Palette.Length) % Palette.Length].Color;
                    Set((ref MapBrushComponent b) => b.Color = next);
                }));
                void Channel(string name, Func<Vector4, float> get, Func<Vector4, float, Vector4> with)
                {
                    void Put(float v) { var color = with(B().Color, Num(v, 0f, 1f)); Set((ref MapBrushComponent b) => b.Color = color); }
                    _props.Add(Prop(name, () => F(get(B().Color)), s => Put(get(B().Color) + s * 0.05f), Put));
                }
                Channel("Colour R", c => c.X, (c, v) => c with { X = v });
                Channel("Colour G", c => c.Y, (c, v) => c with { Y = v });
                Channel("Colour B", c => c.Z, (c, v) => c with { Z = v });
                Channel("Opacity", c => c.W, (c, v) => c with { W = v });
                _props.Add(Prop("Tag", () => B().Tag.ToString(), s => Set((ref MapBrushComponent b) => b.Tag = (BrushTag)(((int)b.Tag + Math.Sign(s) + 6) % 6))));
                _props.Add(Prop("Collide", () => B().Collide ? "yes" : "no", _ => Set((ref MapBrushComponent b) => b.Collide = !b.Collide)));
                _props.Add(Prop("Visible", () => B().Visible ? "yes" : "no", _ => Set((ref MapBrushComponent b) => b.Visible = !b.Visible)));
                break;
            }
            case MapObjectKind.Lane:
            {
                LaneTrackComponent L() => Proto.Get<LaneTrackComponent>(e);
                void Set(ComponentEdit<LaneTrackComponent> edit) => Proto.Edit(e, edit);
                void Count(int v) => Set((ref LaneTrackComponent l) => l.LaneCount = Math.Clamp(v, 1, 9));
                void Width(float v) => Set((ref LaneTrackComponent l) => l.LaneWidth = MathF.Max(0.4f, v));
                void Half(float v) => Set((ref LaneTrackComponent l) => l.HalfLength = MathF.Max(0f, v));
                Yaw(5f);
                _props.Add(Prop("Lanes", () => L().LaneCount.ToString(), s => Count(L().LaneCount + Math.Sign(s)), v => Count((int)MathF.Round(v))));
                _props.Add(Prop("Lane width", () => F(L().LaneWidth), s => Width(L().LaneWidth + s * 0.1f), Width));
                _props.Add(Prop("Half length", () => L().HalfLength <= 0 ? "endless" : F(L().HalfLength), s => Half(L().HalfLength + s * g()), Half));
                _props.Add(Prop("-X end", () => editor.EndLabel(e, -1), s => Set((ref LaneTrackComponent l) => l.EndMin = NextEnd(l.EndMin, s))));
                _props.Add(Prop("+X end", () => editor.EndLabel(e, +1), s => Set((ref LaneTrackComponent l) => l.EndMax = NextEnd(l.EndMax, s))));
                break;
            }
            case MapObjectKind.Zone:
                Vec("Half extents", () => Proto.Get<FreeRoamZoneComponent>(e).HalfExtents, v => Proto.Edit(e, (ref FreeRoamZoneComponent z) => z.HalfExtents = v), g, 0.5f);
                Yaw(5f);
                break;
            case MapObjectKind.Spawn:
            {
                SpawnPointComponent S() => Proto.Get<SpawnPointComponent>(e);
                void Set(ComponentEdit<SpawnPointComponent> edit) => Proto.Edit(e, edit);
                void Team(int v) => Set((ref SpawnPointComponent s) => s.Team = Math.Clamp(v, 0, 8));
                Yaw(15f);
                _props.Add(Prop("Kind", () => S().Kind.ToString(), d => Set((ref SpawnPointComponent s) => s.Kind = (SpawnKind)(((int)s.Kind + Math.Sign(d) + 3) % 3))));
                _props.Add(Prop("Team", () => S().Team.ToString(), d => Team(S().Team + Math.Sign(d)), v => Team((int)MathF.Round(v))));
                _props.Add(Prop("Prototype", () => S().Prototype.Length == 0 ? "(default)" : S().Prototype, d =>
                {
                    var next = Cycle(S().Kind == SpawnKind.Item ? _allProtos : _characterProtos, S().Prototype, Math.Sign(d), allowEmpty: true);
                    Set((ref SpawnPointComponent s) => s.Prototype = next);
                }, null, t => Known(t, hit => Set((ref SpawnPointComponent s) => s.Prototype = hit))));
                break;
            }
            case MapObjectKind.Stamp:
                Stamp(e);
                break;
            case MapObjectKind.Prop:
            {
                Vector3 Scale() => Proto.Get<TransformComponent>(e).Scale;
                void SetScale(Vector3 v) => Proto.Edit(e, (ref TransformComponent t) => t.Scale = v);
                Vec("Rotation", Euler, SetEuler, () => 5f);
                _props.Add(Prop("Scale", () => F(Scale().X), s => SetScale(new Vector3(MathF.Max(0.05f, Scale().X + s * 0.1f))), v => SetScale(new Vector3(MathF.Max(0.05f, v)))));
                Vec("Scale", Scale, SetScale, () => 0.1f, 0.05f);
                _props.Add(Prop("Prototype", () => e.Proto, d => e.Proto = Cycle(_allProtos, e.Proto, Math.Sign(d), allowEmpty: false),
                    null, t => Known(t, hit => e.Proto = hit)));
                break;
            }
        }
    }

    private void Stamp(MapEntity e)
    {
        LevelStampComponent S() => Proto.Get<LevelStampComponent>(e);
        void Set(ComponentEdit<LevelStampComponent> edit) => Proto.Edit(e, edit);
        string F(double v) => v.ToString("0.#######", CultureInfo.InvariantCulture);
        void Row(string name, Func<double> get, Action<double> set, double unit) => _props.Add(Prop(name, () => F(get()), s => set(get() + s * unit), v => set(v)));
        float Around(double v) => (float)Math.IEEERemainder(v, 360.0);

        var levels = MapFiles.List().Where(f => f.Valid && f.Id != editor.MapId).Select(f => f.Id).ToList();
        _props.Add(Prop("Level", () => S().Level, d => { var next = Cycle(levels, S().Level, Math.Sign(d), allowEmpty: false); Set((ref LevelStampComponent s) => s.Level = next); },
            null, t => levels.Find(l => l.Equals(t, StringComparison.OrdinalIgnoreCase)) is { } hit && Is(() => Set((ref LevelStampComponent s) => s.Level = hit))));
        var on = bodies.Landable().ToList();
        _props.Add(Prop("On", () => S().On.Length == 0 ? "(where it stands)" : S().On, d => { var next = Cycle(on, S().On, Math.Sign(d), allowEmpty: true); Set((ref LevelStampComponent s) => s.On = next); }));
        if (S().On.Length > 0)
        {
            Row("Latitude", () => S().Latitude, v => Set((ref LevelStampComponent s) => s.Latitude = Math.Clamp(v, -90.0, 90.0)), 0.1);
            Row("Longitude", () => S().Longitude, v => Set((ref LevelStampComponent s) => s.Longitude = Math.IEEERemainder(v, 360.0)), 0.1);
            Row("Height", () => S().Height, v => Set((ref LevelStampComponent s) => s.Height = v), editor.Grid);
        }
        Row("Heading", () => S().Heading, v => Set((ref LevelStampComponent s) => s.Heading = Around(v)), 5.0);
        Row("Tilt up", () => S().Pitch, v => Set((ref LevelStampComponent s) => s.Pitch = Around(v)), 5.0);
        Row("Tilt over", () => S().Roll, v => Set((ref LevelStampComponent s) => s.Roll = Around(v)), 5.0);
        Row("Speed east", () => S().Velocity.X, v => Set((ref LevelStampComponent s) => s.Velocity.X = (float)v), 1.0);
        Row("Speed up", () => S().Velocity.Y, v => Set((ref LevelStampComponent s) => s.Velocity.Y = (float)v), 1.0);
        Row("Speed north", () => S().Velocity.Z, v => Set((ref LevelStampComponent s) => s.Velocity.Z = (float)v), 1.0);
    }

    private static bool Is(Action done)
    {
        done();
        return true;
    }

    private static string Cycle(List<string> list, string current, int dir, bool allowEmpty)
    {
        var options = allowEmpty ? new List<string> { string.Empty }.Concat(list).ToList() : list;
        if (options.Count == 0) return current;
        int at = options.FindIndex(o => string.Equals(o, current, StringComparison.OrdinalIgnoreCase));
        return options[((at < 0 ? 0 : at) + dir + options.Count) % options.Count];
    }
}
