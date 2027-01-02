using System.Reflection;

namespace Asswipe.Shared.Clothing;

/// <summary>A number of a clothing part that the workshop shows as a row: its name, its limits, and the kinds of part that it means something for (none: all).</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class DialAttribute(string name, float min, float max, params SoftKind[] kinds) : Attribute
{
    public string Name => name;
    public float Min => min;
    public float Max => max;
    /// <summary>It is a share, which is shown in percent, or a plain number. Else it is a length.</summary>
    public bool Share { get; init; }
    public bool Plain { get; init; }
    public bool For(SoftKind kind) => kinds.Length == 0 || kinds.Contains(kind);

    /// <summary>The numbers of a type that have a dial, in the order they are written in.</summary>
    public static IReadOnlyList<(FieldInfo Field, DialAttribute Dial)> Of(Type type) =>
        type.GetFields().Where(f => f.IsDefined(typeof(DialAttribute))).Select(f => (f, f.GetCustomAttribute<DialAttribute>()!)).ToArray();
}
