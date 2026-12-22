using System.Numerics;
using System.Reflection;
using Arch.Core.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Visualizer;
using Asswipe.Shared.YAML;
using LiteNetLib.Utils;

namespace Asswipe.Shared.Network;

public static class EntityComponentHelper
{
    private static readonly List<Type> ReplicatedComponentTypes;
    private static readonly MethodInfo? CachedSerializeMethodTemplate;
    private static readonly MethodInfo? CachedDeserializeMethodTemplate;
    private static readonly MethodInfo? CachedInspectMethodTemplate;

    static EntityComponentHelper()
    {
        ReplicatedComponentTypes = AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(assembly =>
            {
                try { return assembly.GetTypes(); }
                catch { return Type.EmptyTypes; }
            })
            .Where(t => t.IsValueType && !t.IsEnum && typeof(IComponent).IsAssignableFrom(t))
            .Where(t => !t.IsDefined(typeof(NotReplicatedAttribute), false))
            .ToList();

        // 2. Cache internal helper method templates
        CachedSerializeMethodTemplate = typeof(EntityComponentHelper).GetMethod(nameof(SerializeComponentInternal), BindingFlags.NonPublic | BindingFlags.Static);
        CachedDeserializeMethodTemplate = typeof(EntityComponentHelper).GetMethod(nameof(DeserializeComponentInternal), BindingFlags.NonPublic | BindingFlags.Static);
        CachedInspectMethodTemplate = typeof(EntityComponentHelper).GetMethod(nameof(InspectTypedComponent), BindingFlags.NonPublic | BindingFlags.Static);
    }

    public static IReadOnlyList<Type> GetReplicatedComponentTypes() => ReplicatedComponentTypes;

    public static bool HasComponentDynamic(Entity entity, Type componentType)
    {
        var world = World.Worlds[entity.WorldId];
        var method = typeof(World).GetMethods()
            .FirstOrDefault(m => m.Name == "Has"
                              && m.IsGenericMethod
                              && m.GetGenericArguments().Length == 1
                              && m.GetParameters().Length == 1
                              && m.GetParameters()[0].ParameterType == typeof(Entity));

        if (method == null) return false;

        var genericMethod = method.MakeGenericMethod(componentType);
        return (bool)(genericMethod.Invoke(world, new object[] { entity }) ?? false);
    }

    public static void SerializeComponentDynamic(Entity entity, Type componentType, NetDataWriter writer)
    {
        CachedSerializeMethodTemplate?.MakeGenericMethod(componentType).Invoke(null, new object[] { entity, writer });
    }

    public static void DeserializeComponentDynamic(World world, Entity entity, Type componentType, NetDataReader reader)
    {
        CachedDeserializeMethodTemplate?.MakeGenericMethod(componentType).Invoke(null, new object[] { entity, reader, world });
    }

    private static void SerializeComponentInternal<T>(Entity entity, NetDataWriter writer) where T : struct
    {
        var fields = typeof(T).GetFields(BindingFlags.Public | BindingFlags.Instance);
        if (fields.Length == 0) return; // Tag component

        ref T componentInstance = ref entity.Get<T>();
        foreach (var field in fields)
        {
            object? val = field.GetValue(componentInstance);
            WriteFieldData(writer, field.FieldType, val);
        }
    }

    private static void DeserializeComponentInternal<T>(Entity entity, NetDataReader reader, World world) where T : struct
    {
        var fields = typeof(T).GetFields(BindingFlags.Public | BindingFlags.Instance);

        // 1. If it's a zero-field tag component, add it immediately
        if (fields.Length == 0)
        {
            if (!entity.Has<T>())
            {
                entity.Add<T>();
                var addEv = new ComponentAddedEvent(entity, typeof(T));
                EventBus.Send(ref addEv);
            }
            return;
        }

        // 2. Read all fields into a fresh local struct instance (isolated from ECS storage)
        T componentInstance = entity.Has<T>() ? entity.Get<T>() : default;
        object boxed = componentInstance;

        foreach (var field in fields)
        {
            object? val = ReadFieldData(reader, field.FieldType);
            field.SetValue(boxed, val);
        }

        componentInstance = (T)boxed;

        // 3. Determine if this is an Add or an Update
        bool alreadyExists = entity.Has<T>();

        if (!alreadyExists)
        {
            // Attach to Arch first
            entity.Add(ref world, componentInstance);

            // Fire ComponentAddedEvent AFTER data is fully populated
            var addEv = new ComponentAddedEvent(entity, typeof(T));
            EventBus.Send(ref addEv);
        }
        else
        {
            // Update existing component data in Arch
            entity.Set(ref world, componentInstance);
        }

        // 4. Always fire ComponentSetEvent once the final data is committed
        var setEv = new ComponentSetEvent(entity, typeof(T));
        EventBus.Send(ref setEv);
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
            var underlyingType = Enum.GetUnderlyingType(type);
            var underlyingVal = Convert.ChangeType(value, underlyingType);
            WriteFieldData(writer, underlyingType, underlyingVal);
        }
        else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ProtoId<>))
        {
            // Extract the string Id value from the ProtoId<T> property using reflection
            string? idVal = (string?)type.GetProperty("Id")?.GetValue(value);
            writer.Put(idVal ?? string.Empty);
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

    /// <summary>Reads one serialized component into a boxed value without touching any entity (prediction filters).</summary>
    public static object ReadComponentBoxed(Type componentType, NetDataReader reader)
    {
        object box = Activator.CreateInstance(componentType)!;
        foreach (var field in componentType.GetFields(BindingFlags.Public | BindingFlags.Instance))
            field.SetValue(box, ReadFieldData(reader, field.FieldType));
        return box;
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
            var underlyingType = Enum.GetUnderlyingType(type);
            var underlyingVal = ReadFieldData(reader, underlyingType);
            return Enum.ToObject(type, underlyingVal!);
        }
        else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ProtoId<>))
        {
            string idStr = reader.GetString();
            // Instantiate ProtoId<T> dynamically using its string constructor
            return Activator.CreateInstance(type, new object?[] { idStr });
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
        if (CachedInspectMethodTemplate == null) return result;

        foreach (var compType in ReplicatedComponentTypes)
        {
            if (HasComponentDynamic(entity, compType))
            {
                var compItem = new ClientComponentInspectorItem
                {
                    ComponentName = compType.Name
                };

                var inspectMethod = CachedInspectMethodTemplate.MakeGenericMethod(compType);
                if (inspectMethod.Invoke(null, new object[] { entity }) is List<ClientFieldInspectorItem> fields)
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
        ref T instance = ref entity.Get<T>();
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

        // Check if it's a list/enumerable (excluding strings)
        if (val is System.Collections.IEnumerable enumerable && val is not string)
        {
            var items = new List<string>();
            foreach (var item in enumerable)
            {
                items.Add(item?.ToString() ?? "null");
            }

            // Formats output nicely as: [Item1, Item2, Item3]
            return $"[{string.Join(", ", items)}]";
        }

        return val.ToString() ?? "null";
    }
}