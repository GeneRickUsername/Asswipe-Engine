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

    public static bool Same(object? a, object? b) =>
        Same(a, b, new HashSet<(object, object)>(PairReferenceComparer.Instance));

    private static bool Same(object? a, object? b, HashSet<(object, object)> seen)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null || a.GetType() != b.GetType()) return false;
        var type = a.GetType();
        if (IsPlain(type)) return a.Equals(b);
        if (!type.IsValueType && !seen.Add((a, b))) return true;
        if (a is IDictionary left && b is IDictionary right)
        {
            if (left.Count != right.Count) return false;
            foreach (DictionaryEntry entry in left)
                if (!right.Contains(entry.Key) || !Same(entry.Value, right[entry.Key], seen)) return false;
            return true;
        }
        if (a is IList first && b is IList second)
        {
            if (first.Count != second.Count) return false;
            for (int i = 0; i < first.Count; i++)
                if (!Same(first[i], second[i], seen)) return false;
            return true;
        }
        if (IsHashSet(type))
            return SameSet((IEnumerable)a, (IEnumerable)b, type);
        foreach (var field in FieldsOf(type))
            if (!Same(field.GetValue(a), field.GetValue(b), seen)) return false;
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
            else if (array.Length > 0)
            {
                var idx = new int[array.Rank];
                CopyMultiArray(array, copy, idx, 0, done);
            }
            return copy;
        }
        if (from is IDictionary map && CreateLike(from, type) is IDictionary madeMap)
        {
            done[from] = madeMap;
            foreach (DictionaryEntry entry in map) madeMap.Add(Copy(entry.Key, done)!, Copy(entry.Value, done));
            return madeMap;
        }
        if (from is IList list && type.GetConstructor(Type.EmptyTypes) != null)
        {
            var made = (IList)Activator.CreateInstance(type)!;
            done[from] = made;
            foreach (var item in list) made.Add(Copy(item, done));
            return made;
        }
        if (IsHashSet(type) && CreateLike(from, type) is { } madeSet)
        {
            done[from] = madeSet;
            var add = type.GetMethod("Add")!;
            foreach (var item in (IEnumerable)from) add.Invoke(madeSet, [Copy(item, done)]);
            return madeSet;
        }
        object whole = Clone(from);
        if (!type.IsValueType) done[from] = whole;
        foreach (var field in FieldsOf(type)) field.SetValue(whole, Copy(field.GetValue(from), done));
        return whole;
    }

    private static bool IsHashSet(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(HashSet<>);

    private static bool SameSet(IEnumerable left, IEnumerable right, Type type)
    {
        var countProp = type.GetProperty("Count")!;
        if ((int)countProp.GetValue(left)! != (int)countProp.GetValue(right)!) return false;
        var setEquals = type.GetMethod("SetEquals")!;
        return (bool)setEquals.Invoke(left, [right])!;
    }

    private static object? CreateLike(object source, Type type)
    {
        var comparerProp = type.GetProperty("Comparer");
        if (comparerProp != null)
        {
            var comparer = comparerProp.GetValue(source);
            var ctor = type.GetConstructor([comparerProp.PropertyType]);
            if (ctor != null) return ctor.Invoke([comparer]);
        }
        return type.GetConstructor(Type.EmptyTypes) != null ? Activator.CreateInstance(type) : null;
    }

    private static void CopyMultiArray(Array source, Array dest, int[] indices, int dim, Dictionary<object, object> done)
    {
        int len = source.GetLength(dim);
        int lo = source.GetLowerBound(dim);
        for (int i = lo; i < lo + len; i++)
        {
            indices[dim] = i;
            if (dim == source.Rank - 1) dest.SetValue(Copy(source.GetValue(indices), done), indices);
            else CopyMultiArray(source, dest, indices, dim + 1, done);
        }
    }

    private sealed class PairReferenceComparer : IEqualityComparer<(object A, object B)>
    {
        public static readonly PairReferenceComparer Instance = new();
        public bool Equals((object A, object B) x, (object A, object B) y) => ReferenceEquals(x.A, y.A) && ReferenceEquals(x.B, y.B);
        public int GetHashCode((object A, object B) obj) => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.A), System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.B));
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
