using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Client;
using EdgeMq.Client.Exceptions;
using EdgeMq.Model;
using EdgeMq.Service;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Exceptions;
using EdgeMq.Service.Mapping;

namespace EdgeMq.InProcess;

/// <summary>
/// <see cref="IEdgeMqClient"/> which calls the queue engine directly. It fails the same way the HTTP client does:
/// with an <see cref="EdgeClientException"/> carrying the status code the server would have returned.
/// </summary>
public sealed class InProcessEdgeMqClient : IEdgeMqClient
{
    // one instance serves all consumers of the process, so the dequeue lock has to be per queue
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _dequeueLocks = new();
    private readonly QueueManager _queueManager;
    private readonly ConstraintViolationMode _constraintsMode;
    private readonly TimeProvider _timeProvider;
    private readonly DateTimeOffset _started;

    public InProcessEdgeMqClient(QueueManager queueManager, ConstraintViolationMode constraintsMode, TimeProvider timeProvider)
    {
        _queueManager = queueManager;
        _constraintsMode = constraintsMode;
        _timeProvider = timeProvider;
        _started = timeProvider.GetUtcNow();
    }

    public Task<QueueServer> GetQueuesAsync()
    {
        return GetQueuesAsync(CancellationToken.None);
    }

    public Task<QueueServer> GetQueuesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(new QueueServer
        {
            Queues = _queueManager.Queues.Select(queue => queue.ToQueue()).ToImmutableArray(),
            UptimeSeconds = (ulong) Math.Round((_timeProvider.GetUtcNow() - _started).TotalSeconds, 0),
            ConstraintsViolationMode = _constraintsMode == ConstraintViolationMode.ThrowException ? "Fail" : "Ignore",
            Version = typeof(QueueManager).Assembly.GetName().Version?.ToString() ?? string.Empty
        });
    }

    public Task<QueueMetrics> GetMetricsAsync(string queueName)
    {
        return GetMetricsAsync(queueName, CancellationToken.None);
    }

    public Task<QueueMetrics> GetMetricsAsync(string queueName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(GetQueue(queueName).ToQueueMetrics());
    }

    public Task<QueueEnqueueResult> EnqueueAsync(string queueName, string payload)
    {
        return EnqueueAsync(queueName, payload, CancellationToken.None);
    }

    public Task<QueueEnqueueResult> EnqueueAsync(string queueName, string payload, CancellationToken cancellationToken)
    {
        return EnqueueAsync(queueName, payload, ReadOnlyDictionary<string, string>.Empty, cancellationToken);
    }

    public Task<QueueEnqueueResult> EnqueueAsync(string queueName, string payload, IReadOnlyDictionary<string, string> headers)
    {
        return EnqueueAsync(queueName, payload, headers, CancellationToken.None);
    }

    public async Task<QueueEnqueueResult> EnqueueAsync(string queueName, string payload, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);

        var queue = GetQueue(queueName);

        try
        {
            // the engine keeps the reference until the message is stored, the caller may reuse its dictionary
            var added = await queue.EnqueueAsync(payload, new Dictionary<string, string>(headers), cancellationToken);

            return new QueueEnqueueResult(added);
        }
        catch (EdgeQueueInputException exception)
        {
            throw new EdgeClientException(exception.Message, HttpStatusCode.UnprocessableEntity);
        }
        catch (EdgeQueueFaultedException exception)
        {
            throw new EdgeClientException(exception.Message, HttpStatusCode.ServiceUnavailable);
        }
    }

    public Task AcknowledgeAsync(string queueName, Guid batchId)
    {
        return AcknowledgeAsync(queueName, batchId, CancellationToken.None);
    }

    public async Task AcknowledgeAsync(string queueName, Guid batchId, CancellationToken cancellationToken)
    {
        var queue = GetQueue(queueName);

        try
        {
            await queue.AcknowledgeAsync(batchId, cancellationToken);
        }
        catch (EdgeQueueAcknowledgeException exception)
        {
            throw new EdgeClientException(exception.Message, HttpStatusCode.Conflict);
        }
    }

    public Task<ImmutableArray<QueueRawMessage>> PeekAsync(string queueName, int batchSize)
    {
        return PeekAsync(queueName, batchSize, CancellationToken.None);
    }

    public async Task<ImmutableArray<QueueRawMessage>> PeekAsync(string queueName, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        var messages = await GetQueue(queueName).PeekAsync((uint) batchSize, cancellationToken);

        return messages.ToRawMessages();
    }

    public Task<ImmutableArray<QueueRawMessage>> DequeueAsync(string queueName, int batchSize)
    {
        return DequeueAsync(queueName, batchSize, CancellationToken.None);
    }

    public async Task<ImmutableArray<QueueRawMessage>> DequeueAsync(string queueName, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        var messages = await GetQueue(queueName).DequeueAsync((uint) batchSize, cancellationToken);

        return messages.ToRawMessages();
    }

    public async Task DequeueAsync(
        string queueName,
        int batchSize,
        TimeSpan timeOut,
        Func<ImmutableArray<QueueRawMessage>, Task> process,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeOut, TimeSpan.Zero);

        var dequeueLock = _dequeueLocks.GetOrAdd(queueName, _ => new SemaphoreSlim(1, 1));

        await dequeueLock.WaitAsync(cancellationToken);

        try
        {
            // not IEdgeQueue.DequeueAsync: it locks the queue while processing, which stops the incoming
            // messages from being stored and deadlocks a consumer that reads from its own queue
            var messages = await PeekAsync(queueName, batchSize, cancellationToken);

            await Task.Run(() => process(messages), CancellationToken.None).WaitAsync(timeOut, cancellationToken);

            if (messages.Length == 0)
            {
                return;
            }

            await AcknowledgeAsync(queueName, messages[0].BatchId, cancellationToken);
        }
        finally
        {
            dequeueLock.Release();
        }
    }

    private IEdgeQueue GetQueue(string queueName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);

        return _queueManager.TryGetQueue(queueName, out var queue)
            ? queue
            : throw new EdgeClientException($"The queue {queueName} does not exist.", HttpStatusCode.NotFound);
    }
}
