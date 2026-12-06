using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.UI.DevTools;

/// <summary>
/// Reflection helpers for inspecting and editing Arch components at runtime (entity profiler + console 'set').
/// Components are read boxed with GetAllComponents, a field is changed on the box, and the box is written back
/// with the non-generic Set, followed by a ComponentSetEvent so reactive systems see the change.
/// </summary>
public static class ComponentEditor
{
    /// <summary>Components the editor refuses to add/remove: removing them would break the UI or the hierarchy.</summary>
    private static readonly HashSet<Type> ProtectedTypes = new()
    {
        typeof(WidgetComponent), typeof(WidgetRectComponent), typeof(WidgetRootComponent),
        typeof(UiScreenComponent), typeof(UiVisualizerComponent), typeof(DevConsoleComponent),
        typeof(ParentComponent), typeof(ChildrenComponent)
    };

    public static bool TryFindEntity(World world, int id, out Entity entity)
    {
        Entity found = Entity.Null;
        world.Query(new QueryDescription(), (Entity e) =>
        {
            if (e.Id == id) found = e;
        });

        entity = found;
        return found != Entity.Null && world.IsAlive(found);
    }

    public static object[] GetComponents(Entity entity) => entity.IsAlive() ? entity.GetAllComponents()! : Array.Empty<object>();

    /// <summary>Short display name: registry shorthand ("Transform") when the type follows the suffix convention.</summary>
    public static string ShortName(Type type) =>
        type.Name.EndsWith("Component", StringComparison.Ordinal) ? type.Name[..^"Component".Length] : type.Name;

    public static IEnumerable<FieldInfo> GetFields(Type componentType) =>
        componentType.GetFields(BindingFlags.Public | BindingFlags.Instance);

    /// <summary>Whether a field type can be edited from text.</summary>
    public static bool IsEditable(Type type) =>
        type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal)
        || type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Vector4) || type == typeof(Quaternion)
        || type == typeof(Vector2D<int>) || type == typeof(Vector2D<float>) || type == typeof(Vector3D<float>)
        || type == typeof(Vector3D<double>);

    public static string Format(object? value)
    {
        switch (value)
        {
            case null: return "null";
            case string s: return s;
            case float f: return Num(f);
            case double d: return Num(d);
            case bool b: return b ? "true" : "false";
            case Vector2 v: return F(v.X, v.Y);
            case Vector3 v: return F(v.X, v.Y, v.Z);
            case Vector4 v: return F(v.X, v.Y, v.Z, v.W);
            case Quaternion q: return F(q.X, q.Y, q.Z, q.W);
            case Vector2D<int> v: return $"{v.X} {v.Y}";
            case Vector2D<float> v: return F(v.X, v.Y);
            case Vector3D<float> v: return F(v.X, v.Y, v.Z);
            case Vector3D<double> v: return F(v.X, v.Y, v.Z);
            case Entity e: return e == Entity.Null ? "Entity.Null" : $"#{e.Id}";
            case ICollection c: return $"[{c.Count} items]";
            case IFormattable f: return f.ToString(null, CultureInfo.InvariantCulture);
            default: return value.ToString() ?? string.Empty;
        }
    }

    private static string F(params double[] values) => string.Join(" ", values.Select(Num));

    /// <summary>Short, round-trippable-enough number text; huge/tiny magnitudes switch to exponent form.</summary>
    private static string Num(double v)
    {
        double abs = Math.Abs(v);
        string format = abs != 0 && (abs >= 1e7 || abs < 1e-3) ? "0.###E+0" : "0.###";
        return v.ToString(format, CultureInfo.InvariantCulture);
    }

    public static bool TryParse(Type type, string text, out object? value, out string error)
    {
        value = null;
        error = string.Empty;
        text = text.Trim();

        try
        {
            if (type == typeof(string)) { value = text; return true; }

            if (type == typeof(bool))
            {
                switch (text.ToLowerInvariant())
                {
                    case "true" or "1" or "on" or "yes": value = true; return true;
                    case "false" or "0" or "off" or "no": value = false; return true;
                }
                error = $"'{text}' is not a bool (true/false).";
                return false;
            }

            if (type.IsEnum)
            {
                if (Enum.TryParse(type, text, ignoreCase: true, out var parsed)) { value = parsed; return true; }
                error = $"'{text}' is not one of: {string.Join(", ", Enum.GetNames(type))}.";
                return false;
            }

            if (type.IsPrimitive || type == typeof(decimal))
            {
                value = Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
                return true;
            }

            double[] n = ParseNumbers(text);
            if (type == typeof(Vector2) && n.Length == 2) { value = new Vector2((float)n[0], (float)n[1]); return true; }
            if (type == typeof(Vector3) && n.Length == 3) { value = new Vector3((float)n[0], (float)n[1], (float)n[2]); return true; }
            if (type == typeof(Vector4) && n.Length == 4) { value = new Vector4((float)n[0], (float)n[1], (float)n[2], (float)n[3]); return true; }
            if (type == typeof(Quaternion) && n.Length == 4) { value = Quaternion.Normalize(new Quaternion((float)n[0], (float)n[1], (float)n[2], (float)n[3])); return true; }
            if (type == typeof(Quaternion) && n.Length == 3)
            {
                // Euler degrees: yaw pitch roll
                const float deg = MathF.PI / 180f;
                value = Quaternion.CreateFromYawPitchRoll((float)n[0] * deg, (float)n[1] * deg, (float)n[2] * deg);
                return true;
            }
            if (type == typeof(Vector2D<int>) && n.Length == 2) { value = new Vector2D<int>((int)n[0], (int)n[1]); return true; }
            if (type == typeof(Vector2D<float>) && n.Length == 2) { value = new Vector2D<float>((float)n[0], (float)n[1]); return true; }
            if (type == typeof(Vector3D<float>) && n.Length == 3) { value = new Vector3D<float>((float)n[0], (float)n[1], (float)n[2]); return true; }
            if (type == typeof(Vector3D<double>) && n.Length == 3) { value = new Vector3D<double>(n[0], n[1], n[2]); return true; }

            error = IsEditable(type)
                ? $"Expected {ExpectedComponents(type)} numbers for {type.Name}."
                : $"{type.Name} fields cannot be edited from text.";
            return false;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException)
        {
            error = $"'{text}' is not a valid {type.Name}.";
            return false;
        }
    }

    private static int ExpectedComponents(Type type) =>
        type == typeof(Vector2) || type == typeof(Vector2D<int>) || type == typeof(Vector2D<float>) ? 2
        : type == typeof(Vector4) ? 4
        : type == typeof(Quaternion) ? 4
        : 3;

    private static double[] ParseNumbers(string text) =>
        text.Split(new[] { ' ', ',', ';', '(', ')', '[', ']', '<', '>' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture))
            .ToArray();

    /// <summary>Finds a component on the entity by registry shorthand, type name or full name.</summary>
    public static Type? ResolveComponentType(IComponentRegistry registry, Entity entity, string name)
    {
        if (registry.TryGetType(name, out var registered)) return registered;

        foreach (var component in GetComponents(entity))
        {
            var type = component.GetType();
            if (string.Equals(type.Name, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(type.FullName, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ShortName(type), name, StringComparison.OrdinalIgnoreCase))
                return type;
        }

        return null;
    }

    public static bool TrySetField(Entity entity, Type componentType, string fieldName, string text, out string message)
    {
        if (!entity.IsAlive()) { message = "Entity is no longer alive."; return false; }

        object? boxed = GetComponents(entity).FirstOrDefault(c => c.GetType() == componentType);
        if (boxed == null) { message = $"Entity #{entity.Id} has no {componentType.Name}."; return false; }

        var field = componentType.GetField(fieldName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        if (field == null) { message = $"{componentType.Name} has no public field '{fieldName}'."; return false; }
        if (field.IsInitOnly) { message = $"{componentType.Name}.{field.Name} is read-only."; return false; }

        if (!TryParse(field.FieldType, text, out var value, out string error)) { message = error; return false; }

        field.SetValue(boxed, value);
        entity.Set(boxed);
        NotifySet(entity, componentType);

        message = $"#{entity.Id} {ShortName(componentType)}.{field.Name} = {Format(value)}";
        return true;
    }

    public static bool TryAddComponent(World world, Entity entity, Type componentType, out string message)
    {
        if (!entity.IsAlive()) { message = "Entity is no longer alive."; return false; }
        if (ProtectedTypes.Contains(componentType)) { message = $"{componentType.Name} is managed by the engine and can't be added by hand."; return false; }
        if (world.Has(entity, (ComponentType)componentType)) { message = $"#{entity.Id} already has {componentType.Name}."; return false; }
        if (componentType.GetConstructor(Type.EmptyTypes) == null && !componentType.IsValueType) { message = $"{componentType.Name} has no parameterless constructor."; return false; }

        object component = Activator.CreateInstance(componentType)!;
        world.Add(entity, component);

        var added = new ComponentAddedEvent(entity, componentType);
        EventBus.Send(ref added);
        NotifySet(entity, componentType);

        message = $"Added {ShortName(componentType)} to #{entity.Id}.";
        return true;
    }

    public static bool TryRemoveComponent(World world, Entity entity, Type componentType, out string message)
    {
        if (!entity.IsAlive()) { message = "Entity is no longer alive."; return false; }
        if (ProtectedTypes.Contains(componentType) || entity.Has<WidgetComponent>())
        {
            message = $"Refusing to remove {componentType.Name}: it is engine-managed or the entity is a widget.";
            return false;
        }
        if (!world.Has(entity, (ComponentType)componentType)) { message = $"#{entity.Id} has no {componentType.Name}."; return false; }

        var removed = new ComponentRemovedEvent(entity, componentType);
        EventBus.Send(ref removed);
        world.Remove(entity, (ComponentType)componentType);

        message = $"Removed {ShortName(componentType)} from #{entity.Id}.";
        return true;
    }

    private static void NotifySet(Entity entity, Type componentType)
    {
        var set = new ComponentSetEvent(entity, componentType);
        EventBus.Send(ref set);

        // Transforms are recomputed only when flagged dirty
        if (componentType == typeof(TransformComponent) && !entity.Has<TransformDirtyComponent>())
            entity.Add(new TransformDirtyComponent());
    }
}
