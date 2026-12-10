using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using EdgeMq.Service.Configuration;

namespace EdgeMq.Service.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddQueueManager(
        this IServiceCollection services,
        ImmutableArray<EdgeQueueConfiguration> queueConfigs)
    {
        return services.AddSingleton(serviceProvider =>
        {
            var loggerFactory = serviceProvider.GetService<ILoggerFactory>();
            var manager = loggerFactory is not null
                ? new QueueManager(loggerFactory)
                : new QueueManager();

            foreach (var queueConfig in queueConfigs)
            {
                manager.AddQueue(queueConfig);
            }

            return manager;
        });
    }
}