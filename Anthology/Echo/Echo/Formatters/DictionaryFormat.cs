// This file is part of the Prowl Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections;

namespace Prowl.Echo.Formatters;

internal sealed class DictionaryFormat : ISerializationFormat
{
    private static readonly GenerationalCache<Type, Type[]> s_typeArgCache = new();

    public bool CanHandle(Type type) =>
        type.IsAssignableTo(typeof(IDictionary)) &&
        (type.IsGenericType || InheritsEntries(type)) &&
        GetTypeArgs(type).Length >= 2;

    internal static void ClearCache() => s_typeArgCache.Clear();

    // Whether a non-generic type gets its entries from a built-in generic dictionary it extends. A type that may
    // already save them another way is left to the other formats.
    private static bool InheritsEntries(Type type)
    {
        if (type.IsAssignableTo(typeof(ISerializable)) || type.IsAssignableTo(typeof(ISerializationCallbackReceiver)) ||
            type.IsDefined(typeof(FixedEchoStructureAttribute), true))
            return false;

        Type? root = null;
        for (Type? parent = type.BaseType; parent != null; parent = parent.BaseType)
            if (parent.IsGenericType && parent.IsAssignableTo(typeof(IDictionary)))
                root = parent.GetGenericTypeDefinition();
        return root?.Namespace is "System.Collections.Generic" or "System.Collections.Concurrent";
    }

    // The key type followed by the value type, or nothing for a non-generic type without a single pair, such as a Hashtable.
    private static Type[] GetTypeArgs(Type dictType) => s_typeArgCache.GetOrAdd(dictType, static type =>
    {
        // The interface comes first, since a subclass can have no type parameters of its own, or different ones.
        Type[] maps = Array.FindAll(type.GetInterfaces(), i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>));
        return (maps.Length == 1 ? maps[0] : type).GetGenericArguments();
    });

    // Every key/value is stored inside an entry compound rather than as a top-level compound key. That
    // keeps any key string intact (including "", "$id", "$type") and leaves the outer compound free to
    // carry an $id for reference tracking.
    public EchoObject Serialize(Type? targetType, object value, SerializationContext context)
    {
        EchoObject? reference = CollectionReferences.TryWriteReference(value, context, out int id);
        if (reference != null) return reference;

        var dict = (IDictionary)value;
        Type[] typeArgs = GetTypeArgs(value.GetType());
        Type keyType = typeArgs[0], valueType = typeArgs[1];

        var entries = new List<EchoObject>(dict.Count);
        foreach (DictionaryEntry kvp in dict)
        {
            var entry = EchoObject.NewCompound(2);
            entry.Add("key", Serializer.Serialize(keyType, kvp.Key, context));
            entry.Add("value", Serializer.Serialize(valueType, kvp.Value, context));
            entries.Add(entry);
        }

        var compound = EchoObject.NewCompound();
        compound["entries"] = new EchoObject(entries);

        EchoObject? comparerTag = ComparerSupport.Serialize(dict, keyType, context);
        if (comparerTag != null) compound["$comparer"] = comparerTag;

        return CollectionReferences.WrapCompoundBody(compound, id);
    }

    public object? Deserialize(EchoObject value, Type targetType, SerializationContext context)
    {
        List<EchoObject>? entries = null;
        if (value.TagType == EchoType.Compound && value.TryGet("entries", out EchoObject? entriesTag) && entriesTag.TagType == EchoType.List)
            entries = entriesTag.List;

        // Without entries, the data of a non-generic subclass is its plain fields.
        if (entries == null && !targetType.IsGenericType)
            return new AnyObjectFormat().Deserialize(value, targetType, context);

        if (CollectionReferences.TryReadReference(value, context, out object? existing))
            return existing;

        Type[] typeArgs = GetTypeArgs(targetType);
        Type keyType = typeArgs[0], valueType = typeArgs[1];

        object? comparer = ComparerSupport.Deserialize(value.Get("$comparer"), context);
        IDictionary dict;
        try
        {
            dict = (IDictionary)ComparerSupport.CreateCollection(targetType, comparer);
        }
        catch (Exception ex) when (!targetType.IsGenericType)
        {
            // Reads as null like any other object that can't be created, so a collection holding it keeps the rest.
            context.ReportError(SerializationErrorKind.Instance, $"Failed to create instance of type: {targetType}", null, ex);
            return null;
        }
        CollectionReferences.Register(value, dict, context);

        // Current form (and the legacy non-string-key form): an "entries" list of {key,value} compounds.
        if (entries != null)
        {
            foreach (EchoObject entry in entries)
            {
                if (!entry.TryGet("key", out EchoObject? keyTag) || !entry.TryGet("value", out EchoObject? valueTag))
                    throw new InvalidOperationException("Invalid dictionary entry format");

                object? key = Serializer.Deserialize(keyTag, keyType, context);
                if (key != null)
                    dict[key] = Serializer.Deserialize(valueTag, valueType, context);
            }
            return dict;
        }

        // Legacy string-key form: keys were stored as compound keys. Read them all, skipping only Echo's
        // own metadata (older readers dropped every "$"-prefixed key, losing legitimate user keys).
        foreach (KeyValuePair<string, EchoObject> tag in value.Tags)
        {
            if (tag.Key is "$id" or "$type")
                continue;
            dict[tag.Key] = Serializer.Deserialize(tag.Value, valueType, context);
        }
        return dict;
    }
}
