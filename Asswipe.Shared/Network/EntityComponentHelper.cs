using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Flecs.NET.Core;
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
        var serializeMethod = typeof(EntityComponentHelper)
            .GetMethod(nameof(SerializeTypedComponent), BindingFlags.NonPublic | BindingFlags.Static)
            ?.MakeGenericMethod(componentType);

        serializeMethod?.Invoke(null, new object[] { entity, writer });
    }

    public static void DeserializeComponentDynamic(Entity entity, Type componentType, NetDataReader reader)
    {
        var deserializeMethod = typeof(EntityComponentHelper)
            .GetMethod(nameof(DeserializeTypedComponent), BindingFlags.NonPublic | BindingFlags.Static)
            ?.MakeGenericMethod(componentType);

        deserializeMethod?.Invoke(null, new object[] { entity, reader });
    }

    private static void SerializeTypedComponent<T>(Entity entity, NetDataWriter writer) where T : struct
    {
        var fields = typeof(T).GetFields(BindingFlags.Public | BindingFlags.Instance);

        // If it's a tag component (0 fields), we don't need to write any field data
        if (fields.Length == 0) return;

        ref T componentInstance = ref entity.GetMut<T>();
        foreach (var field in fields)
        {
            object? val = field.GetValue(componentInstance);
            WriteFieldData(writer, field.FieldType, val);
        }
    }

    private static void DeserializeTypedComponent<T>(Entity entity, NetDataReader reader) where T : struct
    {
        // Ensure component/tag is registered in the client world context
        entity.CsWorld().Component<T>();

        var fields = typeof(T).GetFields(BindingFlags.Public | BindingFlags.Instance);

        // If it's a zero-field struct, it's a Tag! Use entity.Add instead of entity.Set
        if (fields.Length == 0)
        {
            entity.Add<T>();
            return;
        }

        T componentInstance = default;
        object boxed = componentInstance;

        foreach (var field in fields)
        {
            object? val = ReadFieldData(reader, field.FieldType);
            field.SetValue(boxed, val);
        }

        componentInstance = (T)boxed;
        entity.Set(ref componentInstance);
    }

    private static void WriteFieldData(NetDataWriter writer, Type type, object? value)
    {
        if (type == typeof(float)) writer.Put((float)(value ?? 0f));
        else if (type == typeof(double)) writer.Put((double)(value ?? 0.0));
        else if (type == typeof(int)) writer.Put((int)(value ?? 0));
        else if (type == typeof(long)) writer.Put((long)(value ?? 0L));
        else if (type == typeof(uint)) writer.Put((uint)(value ?? 0U));
        else if (type == typeof(bool)) writer.Put((bool)(value ?? false));
        else if (type == typeof(string)) writer.Put((string)(value ?? string.Empty));
        else if (type == typeof(Vector3))
        {
            var v = (Vector3)(value ?? Vector3.Zero);
            writer.Put(v.X);
            writer.Put(v.Y);
            writer.Put(v.Z);
        }
        else if (type.IsValueType && !type.IsPrimitive)
        {
            // RECURSIVE NESTED STRUCT HANDLER (e.g. Vector3D<double> or custom math structs)
            var subFields = type.GetFields(BindingFlags.Public | BindingFlags.Instance);
            foreach (var subField in subFields)
            {
                WriteFieldData(writer, subField.FieldType, subField.GetValue(value));
            }
        }
    }

    private static object? ReadFieldData(NetDataReader reader, Type type)
    {
        if (type == typeof(float)) return reader.GetFloat();
        if (type == typeof(double)) return reader.GetDouble();
        if (type == typeof(int)) return reader.GetInt();
        if (type == typeof(long)) return reader.GetLong();
        if (type == typeof(uint)) return reader.GetUInt();
        if (type == typeof(bool)) return reader.GetBool();
        if (type == typeof(string)) return reader.GetString();
        if (type == typeof(Vector3))
        {
            return new Vector3(reader.GetFloat(), reader.GetFloat(), reader.GetFloat());
        }
        else if (type.IsValueType && !type.IsPrimitive)
        {
            // RECURSIVE NESTED STRUCT READER
            object? structBox = Activator.CreateInstance(type);
            var subFields = type.GetFields(BindingFlags.Public | BindingFlags.Instance);
            foreach (var subField in subFields)
            {
                object? subVal = ReadFieldData(reader, subField.FieldType);
                subField.SetValue(structBox, subVal);
            }
            return structBox;
        }
        return null;
    }
}