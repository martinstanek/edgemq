using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using EdgeMq.Service.Input;
using EdgeMq.Service.Store;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Exceptions;
using EdgeMq.Service.Store.FileSystem;
using EdgeMq.Service.Store.InMemory;
using EdgeMq.Service.Validation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EdgeMq.Service;

public sealed class QueueManager
{
    private readonly ConcurrentDictionary<string, IEdgeQueue> _queues = [];
    private readonly ILoggerFactory _loggerFactory;

    public QueueManager()
    {
        _loggerFactory = NullLoggerFactory.Instance;
    }

    public QueueManager(ILoggerFactory loggerFactory)
    {
        _loggerFactory = loggerFactory;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        return Task.WhenAll(_queues.Values.Select(queue => queue.StartAsync(cancellationToken)));
    }

    public Task StopAsync()
    {
        return Task.WhenAll(_queues.Values.Select(queue => queue.StopAsync()));
    }

    public QueueManager AddQueue(EdgeQueueConfiguration queueConfiguration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueConfiguration.Name);

        if (!Validations.IsQueueNameValid(queueConfiguration.Name))
        {
            throw new EdgeQueueException($"The provided name {queueConfiguration.Name} for the queue is invalid.");
        }

        if (_queues.ContainsKey(queueConfiguration.Name))
        {
            return this;
        }

        var factory = _loggerFactory.CreateLogger<EdgeQueue>();
        var store = queueConfiguration.IsInMemory
            ? (IMessageStore) new InMemoryMessageStore(queueConfiguration.StoreConfiguration)
            : new FileSystemMessageStore(queueConfiguration.StoreConfiguration, _loggerFactory.CreateLogger<FileSystemMessageStore>());
        var buffer = new InputBuffer(queueConfiguration.BufferConfiguration);
        var queue = new EdgeQueue(buffer, store, queueConfiguration, factory);

        _queues[queueConfiguration.Name] = queue;

        return this;
    }

    private IEdgeQueue GetQueue(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return _queues[name];
    }

    public bool TryGetQueue(string name, [NotNullWhen(true)] out IEdgeQueue? queue)
    {
        return _queues.TryGetValue(name, out queue);
    }

    public IEdgeQueue this[string name] => GetQueue(name);

    public ImmutableArray<string> QueueNames => _queues.Keys.ToImmutableArray();

    public ImmutableArray<IEdgeQueue> Queues => _queues.Values.ToImmutableArray();
}