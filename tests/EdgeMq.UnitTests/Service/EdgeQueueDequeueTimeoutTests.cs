using System;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Service;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Model;
using EdgeMq.Service.Store.InMemory;
using EdgeMq.UnitTests.Support;
using Shouldly;
using Xunit;

namespace EdgeMq.UnitTests.Service;

public sealed class EdgeQueueDequeueTimeoutTests
{
    private static readonly TimeSpan ShortTimeOut = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan SlowProcessing = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Dequeue_ProcessingSlowerThanTimeOut_ThrowsWithinTimeOut()
    {
        var context = new DequeueTimeoutTestsContext();
        using var queue = await context.GetQueueWithMessagesAsync("1", "2");
        var stopwatch = Stopwatch.StartNew();

        await Should.ThrowAsync<TimeoutException>(() => queue.DequeueAsync(10, ShortTimeOut, _ => Task.Delay(SlowProcessing), CancellationToken.None));

        stopwatch.Elapsed.ShouldBeLessThan(SlowProcessing / 2);
    }

    [Fact]
    public async Task Dequeue_ProcessingSlowerThanTimeOut_MessagesStayAndAreDeliveredAgain()
    {
        var context = new DequeueTimeoutTestsContext();
        using var queue = await context.GetQueueWithMessagesAsync("1", "2");
        var redelivered = ImmutableArray<Message>.Empty;

        await Should.ThrowAsync<TimeoutException>(() => queue.DequeueAsync(10, ShortTimeOut, _ => Task.Delay(SlowProcessing), CancellationToken.None));
        await queue.DequeueAsync(10, ShortTimeOut, messages =>
        {
            redelivered = messages;
            return Task.CompletedTask;
        }, CancellationToken.None);

        redelivered.Select(m => m.Payload).ShouldBe(["1", "2"]);
        queue.Metrics.MessageCount.ShouldBe((ulong) 0);
    }

    [Fact]
    public async Task Dequeue_SynchronouslyBlockingProcessing_ThrowsWithinTimeOut()
    {
        var context = new DequeueTimeoutTestsContext();
        using var queue = await context.GetQueueWithMessagesAsync("1");
        var stopwatch = Stopwatch.StartNew();

        await Should.ThrowAsync<TimeoutException>(() => queue.DequeueAsync(10, ShortTimeOut, _ =>
        {
            Thread.Sleep(SlowProcessing / 5);
            return Task.CompletedTask;
        }, CancellationToken.None));

        stopwatch.Elapsed.ShouldBeLessThan(SlowProcessing / 5);
    }

    [Fact]
    public async Task Dequeue_CallerCancelsDuringProcessing_ThrowsAndMessagesStay()
    {
        var context = new DequeueTimeoutTestsContext();
        using var queue = await context.GetQueueWithMessagesAsync("1");
        using var cancellation = new CancellationTokenSource(ShortTimeOut);

        await Should.ThrowAsync<OperationCanceledException>(() => queue.DequeueAsync(10, SlowProcessing, _ => Task.Delay(SlowProcessing), cancellation.Token));

        queue.Metrics.MessageCount.ShouldBe((ulong) 1);
    }

    [Fact]
    public async Task Dequeue_ProcessingFails_ExceptionPropagatesAndMessagesStay()
    {
        var context = new DequeueTimeoutTestsContext();
        using var queue = await context.GetQueueWithMessagesAsync("1");

        await Should.ThrowAsync<InvalidOperationException>(() => queue.DequeueAsync(10, SlowProcessing, _ => throw new InvalidOperationException(), CancellationToken.None));

        queue.Metrics.MessageCount.ShouldBe((ulong) 1);
    }

    [Fact]
    public async Task Dequeue_ProcessingWithinTimeOut_MessagesAcknowledged()
    {
        var context = new DequeueTimeoutTestsContext();
        using var queue = await context.GetQueueWithMessagesAsync("1");

        await queue.DequeueAsync(10, SlowProcessing, _ => Task.Delay(50), CancellationToken.None);

        queue.Metrics.MessageCount.ShouldBe((ulong) 0);
    }

    [Fact]
    public async Task Dequeue_TimeOutNotPositive_Throws()
    {
        var context = new DequeueTimeoutTestsContext();
        using var queue = await context.GetQueueWithMessagesAsync("1");

        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => queue.DequeueAsync(10, TimeSpan.Zero, _ => Task.CompletedTask, CancellationToken.None));
    }

    private sealed class DequeueTimeoutTestsContext
    {
        private readonly QueueTestContext _queueContext = new();

        public async Task<IEdgeQueue> GetQueueWithMessagesAsync(params string[] payloads)
        {
            var queue = _queueContext.GetQueue(new InMemoryMessageStore(new MessageStoreConfiguration()), StoreFailureMode.Ignore);

            await queue.StartAsync(CancellationToken.None);

            foreach (var payload in payloads)
            {
                await queue.EnqueueAsync(payload, CancellationToken.None);
            }

            await _queueContext.WaitUntilAsync(() => queue.Metrics.MessageCount == (ulong) payloads.Length);

            return queue;
        }
    }
}
