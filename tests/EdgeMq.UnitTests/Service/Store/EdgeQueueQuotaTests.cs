using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Store.InMemory;
using EdgeMq.UnitTests.Support;
using Shouldly;
using Xunit;

namespace EdgeMq.UnitTests.Service.Store;

public sealed class EdgeQueueQuotaTests
{
    [Fact]
    public async Task StoreQuotaReached_RestWaitsInBufferUntilSpaceIsFreed()
    {
        var context = new QueueTestContext();
        var store = new InMemoryMessageStore(new MessageStoreConfiguration { MaxMessageCount = 2 });
        using var queue = context.GetQueue(store, StoreFailureMode.Ignore);

        await queue.StartAsync(CancellationToken.None);

        foreach (var payload in new[] { "1", "2", "3", "4" })
        {
            await queue.EnqueueAsync(payload, CancellationToken.None);
        }

        await context.WaitUntilAsync(() => queue.Metrics.MessageCount == 2 && queue.Metrics.BufferMessageCount == 2);
        var first = await queue.DequeueAsync(10, CancellationToken.None);
        await context.WaitUntilAsync(() => queue.Metrics.MessageCount == 2 && queue.Metrics.BufferMessageCount == 0);
        var second = await queue.DequeueAsync(10, CancellationToken.None);

        first.Select(m => m.Payload).ShouldBe(["1", "2"]);
        second.Select(m => m.Payload).ShouldBe(["3", "4"]);
        queue.Metrics.DroppedMessages.ShouldBe((ulong) 0);
    }

    [Fact]
    public async Task MessageLargerThanWholeStore_DroppedAndCounted_LaterMessagesStored()
    {
        var context = new QueueTestContext();
        var store = new InMemoryMessageStore(new MessageStoreConfiguration { MaxMessageSizeBytes = 5 });
        using var queue = context.GetQueue(store, StoreFailureMode.ThrowException);

        await queue.StartAsync(CancellationToken.None);
        await queue.EnqueueAsync("much too large", CancellationToken.None);
        await queue.EnqueueAsync("fits", CancellationToken.None);

        var messages = await context.PeekWithinAsync(queue);

        messages.Select(m => m.Payload).ShouldBe(["fits"]);
        queue.Metrics.DroppedMessages.ShouldBe((ulong) 1);
        queue.Metrics.BufferMessageCount.ShouldBe((ulong) 0);
        queue.IsFaulted.ShouldBeFalse();
    }

    [Fact]
    public void Metrics_MaxBufferMessageSizeBytes_IsTheBufferLimit()
    {
        var context = new QueueTestContext();
        using var queue = context.GetQueue(new InMemoryMessageStore(new MessageStoreConfiguration()), StoreFailureMode.Ignore);

        queue.Metrics.MaxBufferMessageSizeBytes.ShouldBe(Constants.DefaultBufferMaxMessageSizeBytes);
    }
}
