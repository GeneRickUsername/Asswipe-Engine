using System.Numerics;
using System.Reflection;
using Asswipe.Shared.Components;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Maps;

public delegate void ComponentEdit<T>(ref T component) where T : struct;

/// <summary>
/// Typed access to a map entity's components without spawning it (the Map Editor, tools, tests): what it will have is
/// its prototype's fields with the map's overrides on top, and an edit records only what differs from the prototype.
/// </summary>
public static class MapComponents
{
    private const float Deg2Rad = MathF.PI / 180f;

    private static string NameOf<T>() => typeof(T).Name.EndsWith("Component", StringComparison.Ordinal) ? typeof(T).Name[..^"Component".Length] : typeof(T).Name;

    private static Dictionary<string, object>? FromPrototype(PrototypeManager prototypes, string proto, string component)
    {
        var bp = proto.Length == 0 ? null : prototypes.TryGetEntityPrototype(proto);
        return bp?.Components.FirstOrDefault(c => string.Equals(c.Key, component, StringComparison.OrdinalIgnoreCase)).Value;
    }

    public static bool Has<T>(this PrototypeManager prototypes, MapEntity e) where T : struct =>
        e.Component(NameOf<T>()) != null || FromPrototype(prototypes, e.Proto, NameOf<T>()) != null;

    public static T Get<T>(this PrototypeManager prototypes, MapEntity e) where T : struct
    {
        if (!e.Cache.TryGetValue(typeof(T), out var cached))
            e.Cache[typeof(T)] = cached = Build<T>(prototypes, e.Proto, e.Component(NameOf<T>()));
        return (T)cached;
    }

    private static T Build<T>(PrototypeManager prototypes, string proto, Dictionary<string, object>? overrides) where T : struct
    {
        string name = NameOf<T>();
        var fields = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in new[] { FromPrototype(prototypes, proto, name), overrides })
            if (source != null)
                foreach (var (key, value) in source)
                    if (key != "type" && value != null) fields[key] = value;
        var named = fields.ToDictionary(f => Camel(f.Key), f => f.Value);
        return prototypes.TryCreateComponent(name, named, proto, out var built) ? (T)built! : Activator.CreateInstance<T>();
    }

    /// <summary>Changes a component; every field that moved is written as an override, or dropped if it is back to the prototype's.</summary>
    public static void Edit<T>(this PrototypeManager prototypes, MapEntity e, ComponentEdit<T> edit) where T : struct
    {
        string name = NameOf<T>();
        T before = prototypes.Get<T>(e);
        T after = before;
        edit(ref after);
        object baseline = Build<T>(prototypes, e.Proto, null);
        bool inPrototype = FromPrototype(prototypes, e.Proto, name) != null;
        if (!inPrototype && e.Component(name) == null) e.Components.Add(new Dictionary<string, object> { ["type"] = name });
        foreach (var field in ComponentMember.Of(typeof(T)))
        {
            object? was = field.GetValue(before), now = field.GetValue(after);
            if (Equals(was, now) || now == null) continue;
            if (inPrototype && Equals(now, field.GetValue(baseline))) e.RemoveOverride(name, Camel(field.Name), dropEmpty: true);
            else e.SetOverride(name, Camel(field.Name), Encode(now));
        }
        e.Cache.Clear();
    }

    /// <summary>The Transform's rotation as the Euler degrees [pitch, yaw, roll] a map stores.</summary>
    public static Vector3 GetEuler(this PrototypeManager prototypes, MapEntity e)
    {
        if (e.GetOverride("Transform", "rotation") is IList<object> { Count: 3 } v)
            return new Vector3(Number(v[0]), Number(v[1]), Number(v[2]));
        return QuaternionExtensions.ToEulerZYX(prototypes.Get<TransformComponent>(e).Rotation) / Deg2Rad;
    }

    public static void SetEuler(this PrototypeManager prototypes, MapEntity e, Vector3 degrees)
    {
        var baseline = Build<TransformComponent>(prototypes, e.Proto, null).Rotation;
        bool inPrototype = FromPrototype(prototypes, e.Proto, "Transform") != null;
        if (inPrototype && MathF.Abs(Quaternion.Dot(baseline, MapMath.Euler(degrees))) > 0.9999999f)
            e.RemoveOverride("Transform", "rotation", dropEmpty: true);
        else e.SetOverride("Transform", "rotation", Encode(degrees));
    }

    private static float Number(object o) => float.Parse(Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture)!, System.Globalization.CultureInfo.InvariantCulture);

    private static string Camel(string s) => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..];

    /// <summary>A field value in the shape parsed YAML has (strings and lists of strings).</summary>
    private static object Encode(object value) => value switch
    {
        float f => F(f),
        double d => D(d),
        bool b => b ? "true" : "false",
        Vector3 v => List(v.X, v.Y, v.Z),
        Vector3D<double> v => new List<object> { D(v.X), D(v.Y), D(v.Z) },
        Vector4 v => List(v.X, v.Y, v.Z, v.W),
        Quaternion q => List(q.X, q.Y, q.Z, q.W),
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty
    };

    /// <summary>To a hundredth of a millimetre, however far out it is.</summary>
    private static string D(double d) => d.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);

    private static List<object> List(params float[] values) => values.Select(v => (object)F(v)).ToList();
}
