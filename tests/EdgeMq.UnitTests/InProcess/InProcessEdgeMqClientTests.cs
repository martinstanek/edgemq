using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Client;
using EdgeMq.Client.Exceptions;
using EdgeMq.InProcess;
using EdgeMq.Model;
using EdgeMq.Service.Configuration;
using Shouldly;
using Xunit;

namespace EdgeMq.UnitTests.InProcess;

public sealed class InProcessEdgeMqClientTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Enqueue_ThenDequeue_DeliversPayloadAndHeaders_AndAcknowledges()
    {
        await using var engine = await StartAsync();
        var headers = new Dictionary<string, string> { ["key"] = "value" };

        (await engine.Client.EnqueueAsync("first", "payload", headers)).Added.ShouldBeTrue();
        headers["key"] = "changed";

        var received = ImmutableArray<QueueRawMessage>.Empty;
        await WaitForMessagesAsync(engine.Client, "first", 1);
        await engine.Client.DequeueAsync("first", 10, Timeout, m => { received = m; return Task.CompletedTask; }, CancellationToken.None);

        received.Length.ShouldBe(1);
        received[0].Payload.ShouldBe("payload");
        received[0].Headers["key"].ShouldBe("value");
        (await engine.Client.PeekAsync("first", 10)).ShouldBeEmpty();
        (await engine.Client.GetMetricsAsync("first")).ProcessedMessages.ShouldBe(1ul);
    }

    [Fact]
    public async Task Dequeue_ProcessThrows_KeepsMessage()
    {
        await using var engine = await StartAsync();
        await engine.Client.EnqueueAsync("first", "payload");
        await WaitForMessagesAsync(engine.Client, "first", 1);

        await Should.ThrowAsync<InvalidOperationException>(() => engine.Client.DequeueAsync(
            "first", 10, Timeout, _ => throw new InvalidOperationException(), CancellationToken.None));

        (await engine.Client.PeekAsync("first", 10)).Length.ShouldBe(1);
    }

    [Fact]
    public async Task Dequeue_WhileProcessing_OtherQueuesAndIncomingMessagesAreNotBlocked()
    {
        await using var engine = await StartAsync();
        var release = new TaskCompletionSource();
        var processing = new TaskCompletionSource();

        var slow = engine.Client.DequeueAsync("first", 10, Timeout, _ => { processing.SetResult(); return release.Task; }, CancellationToken.None);
        await processing.Task.WaitAsync(Timeout);

        await engine.Client.DequeueAsync("second", 10, Timeout, _ => Task.CompletedTask, CancellationToken.None).WaitAsync(Timeout);
        await engine.Client.EnqueueAsync("first", "arrives meanwhile");
        await WaitForMessagesAsync(engine.Client, "first", 1);

        release.SetResult();
        await slow;
    }

    [Fact]
    public async Task UnknownQueue_ThrowsNotFound()
    {
        await using var engine = await StartAsync();

        var exception = await Should.ThrowAsync<EdgeClientException>(() => engine.Client.EnqueueAsync("missing", "payload"));

        exception.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Acknowledge_ObsoleteBatch_ThrowsConflict()
    {
        await using var engine = await StartAsync();
        await engine.Client.EnqueueAsync("first", "payload");
        await WaitForMessagesAsync(engine.Client, "first", 1);
        await engine.Client.PeekAsync("first", 10);

        var exception = await Should.ThrowAsync<EdgeClientException>(() => engine.Client.AcknowledgeAsync("first", Guid.NewGuid()));

        exception.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData(ConstraintViolationMode.Ignore)]
    [InlineData(ConstraintViolationMode.ThrowException)]
    public async Task Enqueue_PayloadTooBig_FollowsConstraintsMode(ConstraintViolationMode mode)
    {
        await using var engine = await StartAsync(c => c with { MaxPayloadSizeBytes = 4, ConstraintsMode = mode });

        if (mode == ConstraintViolationMode.Ignore)
        {
            (await engine.Client.EnqueueAsync("first", "too big")).Added.ShouldBeFalse();
            return;
        }

        var exception = await Should.ThrowAsync<EdgeClientException>(() => engine.Client.EnqueueAsync("first", "too big"));
        exception.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task FileStore_MessagesSurviveRestart()
    {
        var path = Directory.CreateTempSubdirectory("edgemq-inprocess-").FullName;

        try
        {
            await using (var engine = await StartAsync(c => c with { IsInMemory = false, Path = path }))
            {
                await engine.Client.EnqueueAsync("first", "kept");
                await WaitForMessagesAsync(engine.Client, "first", 1);
            }

            await using var restarted = await StartAsync(c => c with { IsInMemory = false, Path = path });

            var messages = await restarted.Client.PeekAsync("first", 10);
            messages.Length.ShouldBe(1);
            messages[0].Payload.ShouldBe("kept");
        }
        finally
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static Task<EdgeMqEngine> StartAsync(Func<EdgeMqEngineConfiguration, EdgeMqEngineConfiguration>? configure = null)
    {
        var configuration = new EdgeMqEngineConfiguration { Queues = ["first", "second"], IsInMemory = true };

        return EdgeMqEngine.StartAsync(configure?.Invoke(configuration) ?? configuration);
    }

    private static async Task WaitForMessagesAsync(IEdgeMqClient client, string queue, ulong count)
    {
        using var timeout = new CancellationTokenSource(Timeout);

        while ((await client.GetMetricsAsync(queue)).MessageCount < count)
        {
            await Task.Delay(20, timeout.Token);
        }
    }
}
