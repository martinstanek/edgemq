using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Service;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Exceptions;
using EdgeMq.Service.Input;
using EdgeMq.Service.Model;
using EdgeMq.Service.Store;
using Shouldly;
using Xunit;

namespace EdgeMq.UnitTests.Service.Store;

public sealed class EdgeQueueStoreFailureTests
{
    private static readonly TimeSpan TimeOut = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task IgnoreMode_StoreAddFailsOnce_MessageIsNotLost()
    {
        var store = new FlakyMessageStore { FailAdd = attempt => attempt == 1 };
        using var queue = GetQueue(store, StoreFailureMode.Ignore);

        await queue.StartAsync(CancellationToken.None);
        await queue.EnqueueAsync("first", CancellationToken.None);

        var messages = await PeekWithinAsync(queue);

        messages.Select(m => m.Payload).ShouldBe(["first"]);
        queue.IsFaulted.ShouldBeFalse();
        queue.Metrics.ProcessingErrors.ShouldBe((ulong) 1);
        queue.Metrics.BufferMessageCount.ShouldBe((ulong) 0);
    }

    [Fact]
    public async Task IgnoreMode_StoreRejectsBatchOnce_MessageIsNotLost()
    {
        var store = new FlakyMessageStore { RejectAdd = attempt => attempt == 1 };
        using var queue = GetQueue(store, StoreFailureMode.Ignore);

        await queue.StartAsync(CancellationToken.None);
        await queue.EnqueueAsync("first", CancellationToken.None);

        var messages = await PeekWithinAsync(queue);

        messages.Select(m => m.Payload).ShouldBe(["first"]);
        store.AddAttempts.ShouldBeGreaterThanOrEqualTo(2);
        queue.Metrics.ProcessingErrors.ShouldBe((ulong) 0);
    }

    [Fact]
    public async Task IgnoreMode_StoreKeepsFailing_MessagesStayBufferedAndQueueKeepsAccepting()
    {
        var store = new FlakyMessageStore { FailAdd = _ => true };
        using var queue = GetQueue(store, StoreFailureMode.Ignore);

        await queue.StartAsync(CancellationToken.None);
        await queue.EnqueueAsync("first", CancellationToken.None);
        await WaitUntilAsync(() => store.AddAttempts >= 3);

        var accepted = await queue.EnqueueAsync("second", CancellationToken.None);

        accepted.ShouldBeTrue();
        queue.IsFaulted.ShouldBeFalse();
        queue.Metrics.MessageCount.ShouldBe((ulong) 0);
        queue.Metrics.BufferMessageCount.ShouldBe((ulong) 2);
        queue.Metrics.ProcessingErrors.ShouldBeGreaterThanOrEqualTo((ulong) 3);
    }

    [Fact]
    public async Task IgnoreMode_StoreAddFailsMidStream_MessagesStoredInOrder()
    {
        var store = new FlakyMessageStore { FailAdd = attempt => attempt is 2 or 3 };
        using var queue = GetQueue(store, StoreFailureMode.Ignore);

        await queue.StartAsync(CancellationToken.None);
        await queue.EnqueueAsync("1", CancellationToken.None);
        await WaitUntilAsync(() => queue.Metrics.MessageCount == 1);
        await queue.EnqueueAsync("2", CancellationToken.None);
        await queue.EnqueueAsync("3", CancellationToken.None);
        await WaitUntilAsync(() => queue.Metrics.MessageCount == 3);

        var messages = await queue.PeekAsync(10, CancellationToken.None);

        messages.Select(m => m.Payload).ShouldBe(["1", "2", "3"]);
        queue.Metrics.ProcessingErrors.ShouldBe((ulong) 2);
    }

    [Fact]
    public async Task IgnoreMode_StartAsync_StoreInitFails_DoesNotThrowAndRecovers()
    {
        var store = new FlakyMessageStore { FailInit = attempt => attempt == 1 };
        using var queue = GetQueue(store, StoreFailureMode.Ignore);

        await queue.StartAsync(CancellationToken.None);
        await queue.EnqueueAsync("test", CancellationToken.None);

        var messages = await PeekWithinAsync(queue);

        messages.Select(m => m.Payload).ShouldBe(["test"]);
        store.InitAttempts.ShouldBe(2);
        queue.IsFaulted.ShouldBeFalse();
    }

    [Fact]
    public async Task StrictMode_StoreWorks_QueueIsNotFaulted()
    {
        var store = new FlakyMessageStore();
        using var queue = GetQueue(store, StoreFailureMode.ThrowException);

        await queue.StartAsync(CancellationToken.None);
        await queue.EnqueueAsync("test", CancellationToken.None);

        var messages = await PeekWithinAsync(queue);

        messages.Select(m => m.Payload).ShouldBe(["test"]);
        queue.IsFaulted.ShouldBeFalse();
        queue.Metrics.ProcessingErrors.ShouldBe((ulong) 0);
    }

    [Fact]
    public async Task StrictMode_StartAsync_StoreInitFails_ThrowsAndDoesNotRetry()
    {
        var store = new FlakyMessageStore { FailInit = _ => true };
        using var queue = GetQueue(store, StoreFailureMode.ThrowException);

        var exception = await Should.ThrowAsync<EdgeQueueFaultedException>(async () => await queue.StartAsync(CancellationToken.None));
        await Task.Delay(300);

        exception.InnerException.ShouldBeOfType<InvalidOperationException>();
        queue.IsFaulted.ShouldBeTrue();
        queue.Metrics.IsFaulted.ShouldBeTrue();
        store.InitAttempts.ShouldBe(1);
    }

    [Fact]
    public async Task StrictMode_Start_StoreInitFails_QueueFaultedAndRejectsMessages()
    {
        var store = new FlakyMessageStore { FailInit = _ => true };
        using var queue = GetQueue(store, StoreFailureMode.ThrowException);

        await Should.ThrowAsync<EdgeQueueFaultedException>(() => queue.StartAsync(CancellationToken.None));
        await WaitUntilAsync(() => queue.IsFaulted);
        await Task.Delay(300);

        await Should.ThrowAsync<EdgeQueueFaultedException>(() => queue.EnqueueAsync("test", CancellationToken.None));
        store.InitAttempts.ShouldBe(1);
        queue.Metrics.ProcessingErrors.ShouldBe((ulong) 1);
    }

    [Fact]
    public async Task StrictMode_StoreAddFails_QueueFaultedAndMessageKeptInBuffer()
    {
        var store = new FlakyMessageStore { FailAdd = attempt => attempt == 1 };
        using var queue = GetQueue(store, StoreFailureMode.ThrowException);

        await queue.StartAsync(CancellationToken.None);
        await queue.EnqueueAsync("first", CancellationToken.None);
        await WaitUntilAsync(() => queue.IsFaulted);
        await Task.Delay(300);

        var exception = await Should.ThrowAsync<EdgeQueueFaultedException>(() => queue.EnqueueAsync("second", CancellationToken.None));

        exception.InnerException!.Message.ShouldBe("Simulated add failure");
        store.AddAttempts.ShouldBe(1);
        queue.Metrics.MessageCount.ShouldBe((ulong) 0);
        queue.Metrics.BufferMessageCount.ShouldBe((ulong) 1);
        queue.Metrics.ProcessingErrors.ShouldBe((ulong) 1);
    }

    [Fact]
    public async Task StrictMode_StoreAddFails_AlreadyStoredMessagesCanBeDequeued()
    {
        var store = new FlakyMessageStore { FailAdd = attempt => attempt >= 2 };
        using var queue = GetQueue(store, StoreFailureMode.ThrowException);

        await queue.StartAsync(CancellationToken.None);
        await queue.EnqueueAsync("stored", CancellationToken.None);
        await WaitUntilAsync(() => queue.Metrics.MessageCount == 1);
        await queue.EnqueueAsync("pending", CancellationToken.None);
        await WaitUntilAsync(() => queue.IsFaulted);

        var messages = await queue.DequeueAsync(10, CancellationToken.None);

        messages.Select(m => m.Payload).ShouldBe(["stored"]);
        queue.Metrics.MessageCount.ShouldBe((ulong) 0);
        queue.Metrics.BufferMessageCount.ShouldBe((ulong) 1);
    }

    [Fact]
    public async Task StartAsync_CalledTwice_StoreInitializedOnce()
    {
        var store = new FlakyMessageStore();
        using var queue = GetQueue(store, StoreFailureMode.ThrowException);

        await queue.StartAsync(CancellationToken.None);
        await queue.StartAsync(CancellationToken.None);
        await queue.StartAsync(CancellationToken.None);
        await Task.Delay(300);

        store.InitAttempts.ShouldBe(1);
    }

    private static IEdgeQueue GetQueue(IMessageStore store, StoreFailureMode mode)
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

    private static async Task<ImmutableArray<Message>> PeekWithinAsync(IEdgeQueue queue)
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

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeOut;

        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        condition().ShouldBeTrue();
    }
}