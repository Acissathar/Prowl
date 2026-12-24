// This file is part of the Prowl Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace Prowl.Echo.Formatters;

internal sealed class QueueFormat : ISerializationFormat
{
    public bool CanHandle(Type type) => CollectionReferences.CanHandleGenericBase(type, typeof(Queue<>));

    public EchoObject Serialize(Type? targetType, object value, SerializationContext context)
    {
        EchoObject? reference = CollectionReferences.TryWriteReference(value, context, out int id);
        if (reference != null) return reference;

        Type elementType = CollectionReferences.GetBaseElementType(targetType!, typeof(Queue<>));
        IEnumerable queue = value as IEnumerable ?? throw new InvalidOperationException("Expected Queue type");

        List<EchoObject> tags = [];
        foreach (object? item in queue)
            tags.Add(Serializer.Serialize(elementType, item, context));

        return CollectionReferences.WrapListBody(new EchoObject(tags), id);
    }

    [DynamicDependency("Clear", typeof(Queue<>))]
    public object? Deserialize(EchoObject value, Type targetType, SerializationContext context)
    {
        // Legacy saves store Queue subclasses as plain objects; Queue<T> does not implement ICollection<T>.
        if (!CollectionReferences.TryReadListOrFallback(value, targetType, context, !CollectionReferences.IsExactGeneric(targetType, typeof(Queue<>)), out object? existing, out List<EchoObject>? items))
            return existing;

        Type elementType = CollectionReferences.GetBaseElementType(targetType, typeof(Queue<>));

        dynamic? queue = CollectionReferences.TryCreateInstance(targetType, context);
        if (queue == null) return null;
        CollectionReferences.Register(value, queue, context);
        queue.Clear();

        foreach (EchoObject tag in items)
        {
            object? item = Serializer.Deserialize(tag, elementType, context);
            queue.Enqueue((dynamic?)item);
        }

        return queue;
    }
}
