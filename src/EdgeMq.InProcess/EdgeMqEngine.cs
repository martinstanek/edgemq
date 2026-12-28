using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using EdgeMq.Client;
using EdgeMq.Service;
using EdgeMq.Service.Configuration;

namespace EdgeMq.InProcess;

/// <summary>
/// Owns the queues of this process. Create one instance and hand its <see cref="Client"/> to all producers
/// and consumers. Two engines must never share a store path.
/// </summary>
public sealed class EdgeMqEngine : IAsyncDisposable
{
    private readonly QueueManager _queueManager;

    private EdgeMqEngine(QueueManager queueManager, EdgeMqEngineConfiguration configuration, TimeProvider timeProvider)
    {
        _queueManager = queueManager;
        Client = new InProcessEdgeMqClient(queueManager, configuration.ConstraintsMode, timeProvider);
    }

    public IEdgeMqClient Client { get; }

    public static Task<EdgeMqEngine> StartAsync(EdgeMqEngineConfiguration configuration, CancellationToken cancellationToken = default)
    {
        return StartAsync(configuration, NullLoggerFactory.Instance, cancellationToken);
    }

    /// <summary>
    /// Declares and starts the queues. The token only cancels the start, the queues run until the engine is disposed.
    /// </summary>
    public static async Task<EdgeMqEngine> StartAsync(
        EdgeMqEngineConfiguration configuration,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        cancellationToken.ThrowIfCancellationRequested();

        var queueManager = new QueueManager(loggerFactory);

        foreach (var queue in configuration.Queues)
        {
            queueManager.AddQueue(ToQueueConfiguration(queue, configuration));
        }

        await queueManager.StartAsync(CancellationToken.None);

        return new EdgeMqEngine(queueManager, configuration, TimeProvider.System);
    }

    public async ValueTask DisposeAsync()
    {
        await _queueManager.StopAsync();
    }

    private static EdgeQueueConfiguration ToQueueConfiguration(string queue, EdgeMqEngineConfiguration configuration)
    {
        return new EdgeQueueConfiguration
        {
            Name = queue,
            IsInMemory = configuration.IsInMemory,
            StoreFailureMode = configuration.StoreFailureMode,
            BufferConfiguration = new InputBufferConfiguration
            {
                MaxMessageCount = configuration.MaxBufferMessageCount,
                MaxMessageSizeBytes = configuration.MaxBufferMessageSizeBytes,
                MaxPayloadSizeBytes = configuration.MaxPayloadSizeBytes,
                Mode = configuration.ConstraintsMode
            },
            StoreConfiguration = new MessageStoreConfiguration
            {
                Path = Path.Combine(configuration.Path, queue),
                MaxMessageCount = configuration.MaxMessageCount,
                MaxMessageSizeBytes = configuration.MaxMessageSizeBytes
            }
        };
    }
}
