using System.Collections.Immutable;
using System.Linq;
using EdgeMq.Model;
using EdgeMq.Service.Model;

namespace EdgeMq.Service.Mapping;

/// <summary>
/// Maps the engine types to the contract shared by the HTTP API and the in-process client.
/// </summary>
public static class ModelMapping
{
    public static ImmutableArray<QueueRawMessage> ToRawMessages(this ImmutableArray<Message> messages)
    {
        return messages.Select(s => new QueueRawMessage
        {
            Id = s.Id,
            BatchId = s.BatchId,
            Payload = s.Payload,
            Headers = s.Headers
        }).ToImmutableArray();
    }

    public static Queue ToQueue(this IEdgeQueue queue)
    {
        return new Queue
        {
            Name = queue.Name,
            StoreMode = queue.Configuration.IsInMemory ? "InMemory" : "FileSystem",
            Metrics = queue.ToQueueMetrics()
        };
    }

    public static QueueMetrics ToQueueMetrics(this IEdgeQueue queue)
    {
        var metrics = queue.Metrics;

        return new QueueMetrics
        {
            Name = queue.Name,
            MessageCount = metrics.MessageCount,
            MaxMessageCount = metrics.MaxMessageCount,
            MessagesSizeBytes = metrics.MessageSizeBytes,
            ProcessedMessages = metrics.ProcessedMessages,
            MaxMessagesSizeBytes = metrics.MaxMessageSizeBytes,
            BufferMessageCount = metrics.BufferMessageCount,
            MaxBufferMessageCount = metrics.MaxBufferMessageCount,
            BufferMessagesSizeBytes = metrics.BufferMessageSizeBytes,
            MaxBufferMessagesSizeBytes = metrics.MaxBufferMessageSizeBytes,
            MessageCountPressure = SafeDivide(metrics.MessageCount, metrics.MaxMessageCount),
            MessagesSizePressure = SafeDivide(metrics.MessageSizeBytes, metrics.MaxMessageSizeBytes),
            BufferMessageCountPressure = SafeDivide(metrics.BufferMessageCount, metrics.MaxBufferMessageCount),
            BufferMessagesSizePressure = SafeDivide(metrics.BufferMessageSizeBytes, metrics.MaxBufferMessageSizeBytes),
            MessagesInPerSecond = metrics.MessagesInPerSecond,
            MessagesOutPerSecond = metrics.MessagesOutPerSecond,
            ProcessingErrors = metrics.ProcessingErrors,
            IsFaulted = metrics.IsFaulted,
            CorruptedMessages = metrics.CorruptedMessages,
            DroppedMessages = metrics.DroppedMessages,
        };
    }

    private static double SafeDivide(ulong value, ulong max)
    {
        if (max == 0 || value == 0)
        {
            return 0d;
        }

        return value / (double) max;
    }
}
