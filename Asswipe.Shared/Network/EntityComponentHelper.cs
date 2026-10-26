using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Asswipe.Shared.Engine.Visualizer;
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
        else if (type == typeof(byte)) writer.Put((byte)(value ?? (byte)0));
        else if (type == typeof(sbyte)) writer.Put((sbyte)(value ?? (sbyte)0));
        else if (type == typeof(short)) writer.Put((short)(value ?? (short)0));
        else if (type == typeof(ushort)) writer.Put((ushort)(value ?? (ushort)0));
        else if (type == typeof(ulong)) writer.Put((ulong)(value ?? 0UL));
        else if (type == typeof(bool)) writer.Put((bool)(value ?? false));
        else if (type == typeof(string)) writer.Put((string)(value ?? string.Empty));
        else if (type == typeof(Vector3))
        {
            var v = (Vector3)(value ?? Vector3.Zero);
            writer.Put(v.X);
            writer.Put(v.Y);
            writer.Put(v.Z);
        }
        else if (type.IsEnum)
        {
            // UNIVERSAL ENUM HANDLER: Automatically maps to its underlying integral primitive type
            var underlyingType = Enum.GetUnderlyingType(type);
            var underlyingVal = Convert.ChangeType(value, underlyingType);
            WriteFieldData(writer, underlyingType, underlyingVal);
        }
        else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
        {
            var list = (System.Collections.IList)(value ?? Array.Empty<object>());
            writer.Put((ushort)list.Count);
            var itemType = type.GetGenericArguments()[0];
            foreach (var item in list)
            {
                WriteFieldData(writer, itemType, item);
            }
        }
        else if (type.IsValueType && !type.IsPrimitive)
        {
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
        if (type == typeof(byte)) return reader.GetByte();
        if (type == typeof(sbyte)) return reader.GetSByte();
        if (type == typeof(short)) return reader.GetShort();
        if (type == typeof(ushort)) return reader.GetUShort();
        if (type == typeof(ulong)) return reader.GetULong();
        if (type == typeof(bool)) return reader.GetBool();
        if (type == typeof(string)) return reader.GetString();
        if (type == typeof(Vector3))
        {
            return new Vector3(reader.GetFloat(), reader.GetFloat(), reader.GetFloat());
        }
        else if (type.IsEnum)
        {
            // UNIVERSAL ENUM READER: Reads the underlying primitive and converts back to Enum
            var underlyingType = Enum.GetUnderlyingType(type);
            var underlyingVal = ReadFieldData(reader, underlyingType);
            return Enum.ToObject(type, underlyingVal!);
        }
        else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
        {
            ushort count = reader.GetUShort();
            var itemType = type.GetGenericArguments()[0];
            var listType = typeof(List<>).MakeGenericType(itemType);
            var list = (System.Collections.IList)Activator.CreateInstance(listType)!;

            for (ushort i = 0; i < count; i++)
            {
                object? item = ReadFieldData(reader, itemType);
                list.Add(item);
            }
            return list;
        }
        else if (type.IsValueType && !type.IsPrimitive)
        {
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

    public static List<ClientComponentInspectorItem> InspectComponents(Entity entity)
    {
        var result = new List<ClientComponentInspectorItem>();
        foreach (var compType in ReplicatedComponentTypes)
        {
            if (HasComponentDynamic(entity, compType))
            {
                var compItem = new ClientComponentInspectorItem
                {
                    ComponentName = compType.Name
                };

                var inspectMethod = typeof(EntityComponentHelper)
                    .GetMethod(nameof(InspectTypedComponent), BindingFlags.NonPublic | BindingFlags.Static)
                    ?.MakeGenericMethod(compType);

                if (inspectMethod?.Invoke(null, new object[] { entity }) is List<ClientFieldInspectorItem> fields)
                {
                    foreach (var f in fields)
                    {
                        compItem.Fields.Add(f);
                    }
                }

                result.Add(compItem);
            }
        }
        return result;
    }

    private static List<ClientFieldInspectorItem> InspectTypedComponent<T>(Entity entity) where T : struct
    {
        var fieldsList = new List<ClientFieldInspectorItem>();
        ref T instance = ref entity.GetMut<T>();
        var fields = typeof(T).GetFields(BindingFlags.Public | BindingFlags.Instance);

        foreach (var field in fields)
        {
            object? val = field.GetValue(instance);
            fieldsList.Add(new ClientFieldInspectorItem
            {
                FieldName = field.Name,
                FieldValue = FormatValue(val)
            });
        }
        return fieldsList;
    }

    private static string FormatValue(object? val)
    {
        if (val == null) return "null";
        if (val is System.Collections.IEnumerable enumerable && val is not string)
        {
            int count = 0;
            foreach (var _ in enumerable) count++;
            return $"List<{count} items>";
        }
        return val.ToString() ?? "null";
    }
}