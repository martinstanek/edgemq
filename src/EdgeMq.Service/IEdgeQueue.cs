using System;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.Immutable;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Model;

namespace EdgeMq.Service;

public interface IEdgeQueue : IDisposable
{
    Task<bool> EnqueueAsync(string payload, CancellationToken cancellationToken);

    Task<bool> EnqueueAsync(string payload, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken);

    Task DequeueAsync(uint batchSize, TimeSpan timeOut, Func<ImmutableArray<Message>, Task> process, CancellationToken cancellationToken);

    Task<ImmutableArray<Message>> DequeueAsync(uint batchSize, CancellationToken cancellationToken);

    Task<ImmutableArray<Message>> PeekAsync(uint batchSize, CancellationToken cancellationToken);

    Task AcknowledgeAsync(Guid batchId, CancellationToken cancellationToken);

    Task StartAsync(CancellationToken cancellationToken);

    Task StopAsync();

    public string Name { get; }

    public bool IsFaulted { get; }

    public Metrics Metrics { get; }

    public EdgeQueueConfiguration Configuration { get; }
}