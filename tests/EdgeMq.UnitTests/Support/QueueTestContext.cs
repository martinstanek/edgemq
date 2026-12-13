using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Service;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Input;
using EdgeMq.Service.Store;
using EdgeMq.Service.Model;
using Shouldly;

namespace EdgeMq.UnitTests.Support;

internal class QueueTestContext
{
    private static readonly TimeSpan TimeOut = TimeSpan.FromSeconds(5);

    internal IEdgeQueue GetQueue(IMessageStore store, StoreFailureMode mode)
    {
        var bufferConfig = new InputBufferConfiguration();
        var queueConfig = new EdgeQueueConfiguration
        {
            Name = "test",
            IsInMemory = true,
            BufferConfiguration = bufferConfig,
            StoreConfiguration = new MessageStoreConfiguration(),
            StoreFailureMode = mode
        };

        return new EdgeQueue(new InputBuffer(bufferConfig), store, queueConfig);
    }

    internal async Task<ImmutableArray<Message>> PeekWithinAsync(IEdgeQueue queue)
    {
        var deadline = DateTime.UtcNow + TimeOut;
        var messages = ImmutableArray<Message>.Empty;

        while (messages.IsEmpty && DateTime.UtcNow < deadline)
        {
            messages = await queue.PeekAsync(10, CancellationToken.None);

            if (messages.IsEmpty)
            {
                await Task.Delay(50);
            }
        }

        return messages;
    }

    internal async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeOut;

        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        condition().ShouldBeTrue();
    }
}