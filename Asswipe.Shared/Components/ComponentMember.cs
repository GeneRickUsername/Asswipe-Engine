using System.Reflection;

namespace Asswipe.Shared.Components;

/// <summary>On a component's property: files, editors and the console see it, and not the field it is kept in. Networking sends the field.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class StandsForAttribute(string field) : Attribute
{
    public string Field { get; } = field;
}

/// <summary>Something in a component that can be read and set by its name.</summary>
public sealed class ComponentMember(MemberInfo member)
{
    public string Name => member.Name;
    public Type Type => member is FieldInfo f ? f.FieldType : ((PropertyInfo)member).PropertyType;
    public bool ReadOnly => member is FieldInfo { IsInitOnly: true };

    public object? GetValue(object component) => member is FieldInfo f ? f.GetValue(component) : ((PropertyInfo)member).GetValue(component);

    public void SetValue(object component, object? value)
    {
        if (member is FieldInfo f) f.SetValue(component, value);
        else ((PropertyInfo)member).SetValue(component, value);
    }

    /// <summary>The public fields of a component, with the properties that stand for some of them in their place.</summary>
    public static IReadOnlyList<ComponentMember> Of(Type component)
    {
        const BindingFlags open = BindingFlags.Public | BindingFlags.Instance;
        var instead = new Dictionary<string, PropertyInfo>();
        foreach (var property in component.GetProperties(open))
            if (property.GetCustomAttribute<StandsForAttribute>() is { } stands) instead[stands.Field] = property;
        return component.GetFields(open).Select(f => new ComponentMember(instead.TryGetValue(f.Name, out var property) ? property : f)).ToArray();
    }
}
