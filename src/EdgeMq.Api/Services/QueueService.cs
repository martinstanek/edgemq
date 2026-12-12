using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Service;
using Microsoft.Extensions.Hosting;

namespace EdgeMq.Api.Services;

public sealed class QueueService : IHostedService
{
    private readonly QueueManager _queueManager;

    public QueueService(QueueManager queueManager)
    {
        _queueManager = queueManager;
    }
    
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _queueManager.StartAsync(cancellationToken);

        Console.WriteLine(Assembly.GetEntryAssembly()?.GetName().Version?.ToString());
        Console.WriteLine($"Started: {string.Join(',', _queueManager.QueueNames)}");
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return _queueManager.StopAsync().WaitAsync(cancellationToken);
    }
}