using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Text;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Weapons;

/// <summary>Copies and writes small data classes field by field: a new field needs no line of its own in the editors' savers.</summary>
public static class DataYaml
{
    /// <summary>A copy with its own lists and nested data.</summary>
    public static T Copy<T>(T of) where T : class => (T)CopyValue(of)!;

    private static object? CopyValue(object? of)
    {
        if (of == null || of is string || of.GetType().IsValueType) return of;
        var copy = Activator.CreateInstance(of.GetType())!;
        if (of is IList list)
        {
            foreach (var item in list) ((IList)copy).Add(CopyValue(item));
            return copy;
        }
        foreach (var field in Fields(of)) field.SetValue(copy, CopyValue(field.GetValue(of)));
        return copy;
    }

    /// <summary>The fields that are not as they start out, one a line; lists of data one entry a line.</summary>
    public static void Lines(StringBuilder into, object data, string indent)
    {
        foreach (var (name, value) in Changed(data))
        {
            if (value is not IList list) into.Append(indent).Append(name).Append(": ").Append(Value(value)).Append('\n');
            else if (list.Count > 0 && list[0]!.GetType().IsEnum) into.Append(indent).Append(name).Append(": [").AppendJoin(", ", list.Cast<object>()).Append("]\n");
            else if (list.Count > 0)
            {
                into.Append(indent).Append(name).Append(":\n");
                foreach (var item in list) into.Append(indent).Append("- ").Append(Inline(item!)).Append('\n');
            }
        }
    }

    /// <summary>All of it on one line: <c>{ name: "Slide", mass: 0.3 }</c>.</summary>
    public static string Inline(object data) => "{ " + string.Join(", ", Changed(data).Select(f => f.Name + ": " + Value(f.Value))) + " }";

    private static IEnumerable<FieldInfo> Fields(object of) => of.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance);

    private static IEnumerable<(string Name, object Value)> Changed(object data)
    {
        var start = Activator.CreateInstance(data.GetType())!;
        foreach (var field in Fields(data))
            if (field.GetValue(data) is { } value && !value.Equals(field.GetValue(start))
                && !(value is IList emptyList && emptyList.Count == 0)
                && !(Nested(value) && !Changed(value).Any()))
                yield return (char.ToLowerInvariant(field.Name[0]) + field.Name[1..], value);
    }

    private static string Value(object value) => value switch
    {
        string s => Quote(s),
        float f => F(f),
        bool b => b ? "true" : "false",
        Vector3 v => V(v),
        Quaternion q => Q(Quaternion.Normalize(q)),
        IList list => "[" + string.Join(", ", list.Cast<object>().Select(Value)) + "]",
        _ => Nested(value) ? Inline(value) : value.ToString()!
    };

    /// <summary>Data with fields of its own.</summary>
    private static bool Nested(object value) => value is not (string or IList) && !value.GetType().IsValueType;
}
