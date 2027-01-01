using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;

namespace Asswipe.Shared.Editor;

/// <summary>Copies and compares whole documents (lists, dictionaries, plain classes and structs), for an editor's undo.</summary>
public static class StateCopy
{
    private static readonly ConcurrentDictionary<Type, FieldInfo[]> Fields = new();
    private static readonly ConcurrentDictionary<Type, bool> Plains = new();

    /// <summary>A copy that shares nothing which can change.</summary>
    public static T Of<T>(T state) => (T)Copy(state, new Dictionary<object, object>(ReferenceEqualityComparer.Instance))!;

    public static bool Same(object? a, object? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null || a.GetType() != b.GetType()) return false;
        var type = a.GetType();
        if (IsPlain(type)) return a.Equals(b);
        if (a is IDictionary left && b is IDictionary right)
        {
            if (left.Count != right.Count) return false;
            foreach (DictionaryEntry entry in left)
                if (!right.Contains(entry.Key) || !Same(entry.Value, right[entry.Key])) return false;
            return true;
        }
        if (a is IList first && b is IList second)
        {
            if (first.Count != second.Count) return false;
            for (int i = 0; i < first.Count; i++)
                if (!Same(first[i], second[i])) return false;
            return true;
        }
        foreach (var field in FieldsOf(type))
            if (!Same(field.GetValue(a), field.GetValue(b))) return false;
        return true;
    }

    private static object? Copy(object? from, Dictionary<object, object> done)
    {
        if (from == null || IsPlain(from.GetType())) return from;
        if (done.TryGetValue(from, out var already)) return already;
        var type = from.GetType();
        if (from is Array array)
        {
            var copy = (Array)array.Clone();
            done[from] = copy;
            if (array.Rank == 1)
                for (int i = 0; i < copy.Length; i++) copy.SetValue(Copy(array.GetValue(i), done), i);
            return copy;
        }
        if (from is IDictionary or IList && type.GetConstructor(Type.EmptyTypes) != null)
        {
            object made = Activator.CreateInstance(type)!;
            done[from] = made;
            if (from is IDictionary map) foreach (DictionaryEntry entry in map) ((IDictionary)made).Add(entry.Key, Copy(entry.Value, done));
            else foreach (var item in (IList)from) ((IList)made).Add(Copy(item, done));
            return made;
        }
        object whole = Clone(from);
        if (!type.IsValueType) done[from] = whole;
        foreach (var field in FieldsOf(type)) field.SetValue(whole, Copy(field.GetValue(from), done));
        return whole;
    }

    private static readonly Func<object, object> Clone =
        typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<Func<object, object>>();

    /// <summary>Values that hold no reference to anything which can change.</summary>
    private static bool IsPlain(Type type) => Plains.GetOrAdd(type, static t =>
        t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || typeof(Delegate).IsAssignableFrom(t) || typeof(Type).IsAssignableFrom(t)
        || t.IsValueType && FieldsOf(t).All(f => f.FieldType == t || f.FieldType.IsValueType && IsPlain(f.FieldType) || f.FieldType == typeof(string)));

    private static FieldInfo[] FieldsOf(Type type) => Fields.GetOrAdd(type, static t =>
    {
        var all = new List<FieldInfo>();
        for (var at = t; at != null && at != typeof(object); at = at.BaseType)
            all.AddRange(at.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
        return all.ToArray();
    });
}
