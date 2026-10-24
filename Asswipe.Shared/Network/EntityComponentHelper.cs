using System;
using System.Collections.Generic;
using System.Reflection;
using LiteNetLib.Utils;

namespace Asswipe.Shared.Network;

public static class EntityComponentHelper
{
    private static readonly List<Type> ReplicatedComponentTypes = new();

    static EntityComponentHelper()
    {
        ReplicatedComponentTypes = Assembly.GetExecutingAssembly().GetTypes()
            .Where(t => t.IsValueType && !t.IsEnum && typeof(IComponent).IsAssignableFrom(t))
            .ToList();
    }

    public static IReadOnlyList<Type> GetReplicatedComponentTypes() => ReplicatedComponentTypes;

    public static bool HasComponentDynamic(Entity entity, Type componentType)
    {
        var method = typeof(Entity).GetMethods()
            .FirstOrDefault(m => m.Name == "Has" && m.IsGenericMethod && m.GetParameters().Length == 0);

        if (method == null) return false;

        var genericMethod = method.MakeGenericMethod(componentType);
        return (bool)(genericMethod.Invoke(entity, null) ?? false);
    }

    public static void SerializeComponentDynamic(Entity entity, Type componentType, NetDataWriter writer)
    {
        // Invoke our private void-returning generic wrapper via reflection instead of entity.Get<T>() directly
        var serializeMethod = typeof(EntityComponentHelper)
            .GetMethod(nameof(SerializeTypedComponent), BindingFlags.NonPublic | BindingFlags.Static)
            ?.MakeGenericMethod(componentType);

        serializeMethod?.Invoke(null, new object[] { entity, writer });
    }

    // SAFE WRAPPER: Handles the `ref T` return locally in compiled code where C# supports it natively
    private static void SerializeTypedComponent<T>(Entity entity, NetDataWriter writer) where T : struct
    {
        ref T componentInstance = ref entity.GetMut<T>();

        var fields = typeof(T).GetFields(BindingFlags.Public | BindingFlags.Instance);
        foreach (var field in fields)
        {
            object? val = field.GetValue(componentInstance);
            WritePrimitiveOrStruct(writer, field.FieldType, val);
        }
    }

    private static void WritePrimitiveOrStruct(NetDataWriter writer, Type type, object? value)
    {
        if (type == typeof(float)) writer.Put((float)(value ?? 0f));
        else if (type == typeof(int)) writer.Put((int)(value ?? 0));
        else if (type == typeof(bool)) writer.Put((bool)(value ?? false));
        else if (type == typeof(string)) writer.Put((string)(value ?? string.Empty));
        // Add handlers for Vector3, Quats, etc. as needed by your engine serialization rules
    }
}