using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Model;

namespace EdgeMq.Client;

public interface IEdgeMqClient
{
    Task<QueueServer> GetQueuesAsync();

    Task<QueueServer> GetQueuesAsync(CancellationToken cancellationToken);

    Task<QueueMetrics> GetMetricsAsync(string queueName);

    Task<QueueMetrics> GetMetricsAsync(string queueName, CancellationToken cancellationToken);

    Task<QueueEnqueueResult> EnqueueAsync(string queueName, string payload);

    Task<QueueEnqueueResult> EnqueueAsync(string queueName, string payload, CancellationToken cancellationToken);

    Task<QueueEnqueueResult> EnqueueAsync(string queueName, string payload, IReadOnlyDictionary<string, string> headers);

    Task<QueueEnqueueResult> EnqueueAsync(string queueName, string payload, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken);

    Task AcknowledgeAsync(string queueName, Guid batchId);

    Task AcknowledgeAsync(string queueName, Guid batchId, CancellationToken cancellationToken);

    Task<ImmutableArray<QueueRawMessage>> PeekAsync(string queueName, int batchSize);

    Task<ImmutableArray<QueueRawMessage>> PeekAsync(string queueName, int batchSize, CancellationToken cancellationToken);

    Task<ImmutableArray<QueueRawMessage>> DequeueAsync(string queueName, int batchSize);

    Task<ImmutableArray<QueueRawMessage>> DequeueAsync(string queueName, int batchSize, CancellationToken cancellationToken);

    Task DequeueAsync(
        string queueName,
        int batchSize,
        TimeSpan timeOut,
        Func<ImmutableArray<QueueRawMessage>, Task> process,
        CancellationToken cancellationToken);
}