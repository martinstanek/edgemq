using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.AspNetCore.Mvc.Testing;
using EdgeMq.Api.Configuration;
using EdgeMq.Service.Configuration;
using EdgeMq.Model;
using EdgeMq.Client;
using EdgeMq.Client.Exceptions;
using EdgeMq.Service.Exceptions;
using EdgeMq.UnitTests.Support;
using Shouldly;
using Xunit;

namespace EdgeMq.UnitTests.Api;

public sealed class EdgeMqApiTests
{
    [Fact]
    public async Task GetQueues_QueueIsDefined_QueueIsReported()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();
        var client = context.GetClient();

        var queues = await client.GetQueuesAsync();

        queues.Queues.Length.ShouldBe(1);
        queues.Queues.Single().Name.ShouldBe(queueName);
    }

    [Theory]
    [InlineData(QueueStoreMode.InMemory)]
    [InlineData(QueueStoreMode.FileSystem)]
    public async Task Peek_NoMessagesAdded_QueueIsEmpty(QueueStoreMode storeMode)
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(storeMode: storeMode);

        var client = context.GetClient();

        var messages = await client.PeekAsync(queueName, batchSize: 100);
        var stats = await client.GetMetricsAsync(queueName);

        messages.ShouldBeEmpty();
        stats.Name.ShouldBe(queueName);
        stats.MessageCount.ShouldBe((uint)0);
    }

    [Fact]
    public async Task Peek_KeyNotProvided_NotAuthorized_Throws()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(apiKey: "test-key");

        var client = context.GetClient();

        var exception = await Should.ThrowAsync<EdgeClientException>(() => client.PeekAsync(queueName, 10));

        exception.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Peek_KeyIsInvalid_NotAuthorized_Throws()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        var clientConfig = new EdgeMqClientConfiguration { ApiKey = "test-key-1" };

        context.DeclareVariables(apiKey: "test-key");

        var client = context.GetClient(clientConfig);

        var exception = await Should.ThrowAsync<EdgeClientException>(() => client.PeekAsync(queueName, 10));

        exception.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Peek_KeyIsValid_Authorized()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        var clientConfig = new EdgeMqClientConfiguration { ApiKey = "test-key" };

        context.DeclareVariables(apiKey: "test-key");

        var client = context.GetClient(clientConfig);

        await client.PeekAsync(queueName, 10);
    }

    [Theory]
    [InlineData(QueueStoreMode.InMemory)]
    [InlineData(QueueStoreMode.FileSystem)]
    public async Task Dequeue_MessagesAdded_QueueIsEmpty(QueueStoreMode storeMode)
    {
        const string queueName = "default";
        const string payload = "hallo";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(storeMode: storeMode);

        var client = context.GetClient();

        await client.EnqueueAsync(queueName, payload);

        await Task.Delay(1000, CancellationToken.None);

        var messages = await client.DequeueAsync(queueName, batchSize: 100);
        var stats = await client.GetMetricsAsync(queueName);

        messages.Length.ShouldBe(1);
        messages.First().Payload.ShouldBe(payload);
        stats.Name.ShouldBe(queueName);
        stats.MessageCount.ShouldBe((uint) 0);
    }

    [Fact]
    public async Task Dequeue_WithTimeOut_ProcessingSlower_ThrowsAndMessagesStay()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables();

        var client = context.GetClient();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        await client.EnqueueAsync(queueName, "hallo");
        await context.WaitForMetricsAsync(queueName, m => m.MessageCount == 1);

        await Should.ThrowAsync<TimeoutException>(() => client.DequeueAsync(queueName, 10, TimeSpan.FromMilliseconds(200), _ => Task.Delay(TimeSpan.FromSeconds(5)), CancellationToken.None));

        var stats = await client.GetMetricsAsync(queueName);

        stopwatch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(3));
        stats.MessageCount.ShouldBe((ulong) 1);
    }

    [Theory]
    [InlineData(QueueStoreMode.InMemory)]
    [InlineData(QueueStoreMode.FileSystem)]
    public async Task Dequeue_MultipleQueues_QueuesAreEmpty(QueueStoreMode storeMode)
    {
        const string payload = "hallo";
        const string queue1 = "test-queue1";
        const string queue2 = "test-queue2";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(queues: $"{queue1}, {queue2}", storeMode: storeMode);

        var client = context.GetClient();

        await client.EnqueueAsync(queue1, payload);
        await client.EnqueueAsync(queue1, payload);
        await client.EnqueueAsync(queue2, payload);
        await client.EnqueueAsync(queue2, payload);

        await Task.Delay(1000, CancellationToken.None);

        var stats1 = await client.GetMetricsAsync(queue1);
        var stats2 = await client.GetMetricsAsync(queue2);
        var messages1 = await client.DequeueAsync(queue1, batchSize: 100);
        var messages2 = await client.DequeueAsync(queue2, batchSize: 100);
        var statsPost1 = await client.GetMetricsAsync(queue1);
        var statsPost2 = await client.GetMetricsAsync(queue2);

        stats1.MessageCount.ShouldBe((ulong) 2);
        stats2.MessageCount.ShouldBe((ulong) 2);
        messages1.Length.ShouldBe(2);
        messages2.Length.ShouldBe(2);
        statsPost1.MessageCount.ShouldBe((ulong) 0);
        statsPost2.MessageCount.ShouldBe((ulong) 0);
    }

    [Theory]
    [InlineData(QueueStoreMode.InMemory)]
    [InlineData(QueueStoreMode.FileSystem)]
    public async Task Dequeue_HeadersUsed_HeadersReturned(QueueStoreMode storeMode)
    {
        const string queueName = "default";
        const string payload = "hallo";

        using var context = new EdgeMqApiTestsContext();
        var headers = new Dictionary<string, string> { {"key1", "value1"}, {"key2", "value2"} };

        context.DeclareVariables(storeMode: storeMode);

        var client = context.GetClient();

        await client.EnqueueAsync(queueName, payload, headers);

        await Task.Delay(1000, CancellationToken.None);

        var messages = await client.DequeueAsync(queueName, batchSize: 100);

        messages.First().Headers["key1"].ShouldBe("value1");
        messages.First().Headers["key2"].ShouldBe("value2");
    }

    [Theory]
    [InlineData("GET", "/v1/queues/unknown?batchSize=10")]
    [InlineData("GET", "/v1/queues/unknown/peek?batchSize=10")]
    [InlineData("GET", "/v1/queues/unknown/stats")]
    [InlineData("POST", "/v1/queues/unknown")]
    [InlineData("PATCH", "/v1/queues/unknown?batchId=00000000-0000-0000-0000-000000000001")]
    public async Task UnknownQueue_ReturnsNotFound(string method, string url)
    {
        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables();
        context.GetClient();

        var response = await context.SendRawAsync(method, url);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.ContentType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task UnknownQueue_WrongApiKey_ReturnsUnauthorized()
    {
        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(apiKey: "test-key");
        context.GetClient(new EdgeMqClientConfiguration { ApiKey = "wrong-key" });

        var response = await context.SendRawAsync("GET", "/v1/queues/unknown/peek?batchSize=10");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("/v1/queues/default?batchSize=0")]
    [InlineData("/v1/queues/default?batchSize=-1")]
    [InlineData("/v1/queues/default/peek?batchSize=0")]
    [InlineData("/v1/queues/default/peek?batchSize=-1")]
    public async Task BatchSizeNotPositive_ReturnsBadRequest(string url)
    {
        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables();
        context.GetClient();

        var response = await context.SendRawAsync("GET", url);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.ContentType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task Acknowledge_StaleBatchId_ReturnsConflict()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables();

        var client = context.GetClient();

        await client.EnqueueAsync(queueName, "hallo");
        var firstPeek = await context.PeekUntilPeekedAsync(queueName, batchSize: 10);
        await client.PeekAsync(queueName, 10);

        var exception = await Should.ThrowAsync<EdgeClientException>(() => client.AcknowledgeAsync(queueName, firstPeek.First().BatchId));
        var stats = await client.GetMetricsAsync(queueName);

        exception.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        stats.MessageCount.ShouldBe((ulong) 1);
    }

    [Fact]
    public async Task Cors_NotConfigured_OtherOriginNotAllowed()
    {
        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables();
        context.GetClient();

        var allowedOrigin = await context.GetAllowedOriginAsync("/v1/queues", "http://evil.test");

        allowedOrigin.ShouldBeNull();
    }

    [Fact]
    public async Task Cors_OriginListed_ThatOriginAllowed()
    {
        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables();
        context.DeclareCorsOrigins("http://dashboard.test, http://other.test");
        context.GetClient();

        var allowedOrigin = await context.GetAllowedOriginAsync("/v1/queues", "http://other.test");

        allowedOrigin.ShouldBe("http://other.test");
    }

    [Fact]
    public async Task Cors_OriginNotListed_NotAllowed()
    {
        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables();
        context.DeclareCorsOrigins("http://dashboard.test");
        context.GetClient();

        var allowedOrigin = await context.GetAllowedOriginAsync("/v1/queues", "http://evil.test");

        allowedOrigin.ShouldBeNull();
    }

    [Fact]
    public async Task Cors_Wildcard_AnyOriginAllowed()
    {
        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables();
        context.DeclareCorsOrigins("*");
        context.GetClient();

        var allowedOrigin = await context.GetAllowedOriginAsync("/v1/queues", "http://anything.test");

        allowedOrigin.ShouldBe("*");
    }

    [Fact]
    public async Task Cors_PreflightFromListedOrigin_ApiKeyAndMessageHeadersAllowed()
    {
        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables();
        context.DeclareCorsOrigins("http://dashboard.test");
        context.GetClient();

        var preflight = await context.PreflightAsync("/v1/queues/default", "http://dashboard.test", "POST", "x-api-key, x-edgemq-origin");

        preflight.AllowedOrigin.ShouldBe("http://dashboard.test");
        preflight.AllowedHeaders.ShouldContain("x-api-key");
        preflight.AllowedHeaders.ShouldContain("x-edgemq-origin");
    }

    [Fact]
    public async Task Cors_PreflightFromOtherOrigin_NotAllowed()
    {
        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables();
        context.DeclareCorsOrigins("http://dashboard.test");
        context.GetClient();

        var preflight = await context.PreflightAsync("/v1/queues/default", "http://evil.test", "POST", "x-api-key");

        preflight.AllowedOrigin.ShouldBeNull();
    }

    [Fact]
    public async Task Enqueue_HeaderPrefixInAnyLetterCase_HeadersStored()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables();

        context.GetClient();

        await context.EnqueueRawAsync(queueName, "hallo", ("x-edgemq-origin", "plc-1"), ("X-EDGEMQ-line", "2"), ("X-Other", "ignored"));

        var messages = await context.PeekUntilPeekedAsync(queueName, batchSize: 10);

        messages.Single().Headers.ShouldBe(new Dictionary<string, string> { { "origin", "plc-1" }, { "line", "2" } }, ignoreOrder: true);
    }

    [Fact]
    public async Task Enqueue_HeaderNameRepeatsPrefix_OnlyLeadingPrefixRemoved()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables();

        context.GetClient();

        await context.EnqueueRawAsync(queueName, "hallo", ("X-EdgeMq-X-EdgeMq-origin", "plc-1"));

        var messages = await context.PeekUntilPeekedAsync(queueName, batchSize: 10);

        messages.Single().Headers.Keys.ShouldBe(["X-EdgeMq-origin"]);
    }

    [Theory]
    [InlineData(QueueStoreMode.InMemory)]
    [InlineData(QueueStoreMode.FileSystem)]
    public async Task Dequeue_HeadersUsedMultipleMessages_HeadersReturned(QueueStoreMode storeMode)
    {
        const string queueName = "default";
        const string payload = "hallo";

        using var context = new EdgeMqApiTestsContext();
        var headers1 = new Dictionary<string, string> { {"key", "value1"} };
        var headers2 = new Dictionary<string, string> { {"key", "value2"} };
        var headers3 = new Dictionary<string, string> { {"key", "value3"} };

        context.DeclareVariables(storeMode: storeMode);

        var client = context.GetClient();

        await client.EnqueueAsync(queueName, payload, headers1);
        await client.EnqueueAsync(queueName, payload, headers2);
        await client.EnqueueAsync(queueName, payload, headers3);

        await Task.Delay(1000, CancellationToken.None);

        var messages = await client.DequeueAsync(queueName, batchSize: 100);

        messages.Length.ShouldBe(3);
        messages.Any(a => a.Headers["key"].Equals("value1")).ShouldBeTrue();
        messages.Any(a => a.Headers["key"].Equals("value2")).ShouldBeTrue();
        messages.Any(a => a.Headers["key"].Equals("value3")).ShouldBeTrue();
    }

    [Fact]
    public async Task DequeueByProcessing_MessagesAdded_QueueIsEmpty()
    {
        const string queueName = "default";
        const string payload = "hallo";

        using var context = new EdgeMqApiTestsContext();
        var client = context.GetClient();
        var timeOut = TimeSpan.FromSeconds(5);
        var token = CancellationToken.None;

        await client.EnqueueAsync(queueName, payload, token);
        await client.EnqueueAsync(queueName, payload, token);
        await client.EnqueueAsync(queueName, payload, token);

        await Task.Delay(1000, token);

        await client.DequeueAsync(queueName, batchSize: 100, timeOut, messages =>
        {
            messages.Length.ShouldBe(3);

            return Task.CompletedTask;

        }, token);

        var stats = await client.GetMetricsAsync(queueName, token);

        stats.MessageCount.ShouldBe((uint) 0);

        await client.DequeueAsync(queueName, batchSize: 100, timeOut, messages =>
        {
            messages.Length.ShouldBe(0);

            return Task.CompletedTask;

        }, token);
    }

    [Fact]
    public async Task DequeueByProcessing_BatchSizeDefined_BatchSizeRespected()
    {
        const string queueName = "default";
        const string payload = "hallo";

        using var context = new EdgeMqApiTestsContext();
        var client = context.GetClient();
        var timeOut = TimeSpan.FromSeconds(5);
        var token = CancellationToken.None;

        await client.EnqueueAsync(queueName, payload, token);
        await client.EnqueueAsync(queueName, payload, token);
        await client.EnqueueAsync(queueName, payload, token);

        await Task.Delay(1000, token);

        await client.DequeueAsync(queueName, batchSize: 2, timeOut, messages =>
        {
            messages.Length.ShouldBe(2);

            return Task.CompletedTask;

        }, token);

        var stats = await client.GetMetricsAsync(queueName, token);

        stats.MessageCount.ShouldBe((uint) 1);

        await client.DequeueAsync(queueName, batchSize: 1, timeOut, messages =>
        {
            messages.Length.ShouldBe(1);

            return Task.CompletedTask;

        }, token);

        stats = await client.GetMetricsAsync(queueName, token);

        stats.MessageCount.ShouldBe((uint) 0);
    }

    [Fact]
    public async Task Dequeue_KeyNotProvided_NotAuthorized_Throws()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(apiKey: "test-key");

        var client = context.GetClient();

        var exception = await Should.ThrowAsync<EdgeClientException>(() => client.DequeueAsync(queueName, 10));

        exception.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Dequeue_KeyIsInvalid_NotAuthorized_Throws()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        var clientConfig = new EdgeMqClientConfiguration { ApiKey = "test-key-1" };

        context.DeclareVariables(apiKey: "test-key");

        var client = context.GetClient(clientConfig);

        var exception = await Should.ThrowAsync<EdgeClientException>(() => client.DequeueAsync(queueName, 10));

        exception.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Dequeue_KeyIsValid_Authorized()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        var clientConfig = new EdgeMqClientConfiguration { ApiKey = "test-key" };

        context.DeclareVariables(apiKey: "test-key");

        var client = context.GetClient(clientConfig);

        await client.DequeueAsync(queueName, 10);
    }

    [Fact]
    public async Task Acknowledge_MessagesAdded_QueueIsEmpty()
    {
        const string queueName = "default";
        const string payload = "hallo";

        using var context = new EdgeMqApiTestsContext();
        var client = context.GetClient();

        await client.EnqueueAsync(queueName, payload);
        await client.EnqueueAsync(queueName, payload);

        var messages = await context.PeekUntilPeekedAsync(queueName, batchSize: 100);

        await client.AcknowledgeAsync(queueName, messages.First().BatchId);

        var stats = await client.GetMetricsAsync(queueName);

        stats.Name.ShouldBe(queueName);
        stats.MessageCount.ShouldBe((uint)0);
    }

    [Fact]
    public async Task Acknowledge_KeyNotProvided_NotAuthorized_Throws()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(apiKey: "test-key");

        var client = context.GetClient();

        var exception = await Should.ThrowAsync<EdgeClientException>(() => client.AcknowledgeAsync(queueName, Guid.NewGuid(), CancellationToken.None));

        exception.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Acknowledge_KeyIsInvalid_NotAuthorized_Throws()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        var clientConfig = new EdgeMqClientConfiguration { ApiKey = "test-key-1" };

        context.DeclareVariables(apiKey: "test-key");

        var client = context.GetClient(clientConfig);

        var exception = await Should.ThrowAsync<EdgeClientException>(() => client.AcknowledgeAsync(queueName, Guid.NewGuid()));

        exception.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Acknowledge_KeyIsValid_Authorized()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        var clientConfig = new EdgeMqClientConfiguration { ApiKey = "test-key" };

        context.DeclareVariables(apiKey: "test-key");

        var client = context.GetClient(clientConfig);

        await client.EnqueueAsync(queueName, "test");
        await Task.Delay(1000);
        var message = await client.PeekAsync(queueName, 10);
        await client.AcknowledgeAsync(queueName, message.First().BatchId);
    }

    [Theory]
    [InlineData(QueueStoreMode.InMemory)]
    [InlineData(QueueStoreMode.FileSystem)]
    public async Task Enqueue_PayloadSizeTooBig_ModeSetToFail_Throws(QueueStoreMode storeMode)
    {
        const string queueName = "default";
        const string payload = "hallo";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(storeMode: storeMode, maxPayloadSize: 4, ignoreConstraintsViolation: false);

        var client = context.GetClient();

        var exception = await Should.ThrowAsync<EdgeClientException>(() => client.EnqueueAsync(queueName, payload));

        exception.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Theory]
    [InlineData(QueueStoreMode.InMemory)]
    [InlineData(QueueStoreMode.FileSystem)]
    public async Task Enqueue_PayloadSizeTooBig_ModeSetToIgnore_DoesNotThrow_ReturnsFalse(QueueStoreMode storeMode)
    {
        const string queueName = "default";
        const string payload = "hallo";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(storeMode: storeMode, maxPayloadSize: 4, ignoreConstraintsViolation: true);

        var client = context.GetClient();
        var result = await client.EnqueueAsync(queueName, payload);

        result.Added.ShouldBe(false);
    }

    [Theory]
    [InlineData(QueueStoreMode.InMemory)]
    [InlineData(QueueStoreMode.FileSystem)]
    public async Task Enqueue_PayloadSizeIsOk_ModeSetToIgnore_DoesNotThrow_ReturnsTrue(QueueStoreMode storeMode)
    {
        const string queueName = "default";
        const string payload = "hallo";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(storeMode: storeMode, maxPayloadSize: 10, ignoreConstraintsViolation: true);

        var client = context.GetClient();
        var result = await client.EnqueueAsync(queueName, payload);

        result.Added.ShouldBe(true);
    }

    [Theory]
    [InlineData(QueueStoreMode.InMemory)]
    [InlineData(QueueStoreMode.FileSystem)]
    public async Task Enqueue_MaximumCountReached_ModeSetToFail_Throws(QueueStoreMode storeMode)
    {
        const string queueName = "default";
        const string payload = "hallo";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(
            storeMode: storeMode,
            maxMessageCount: 2,
            maxBufferMessageCount: 1,
            ignoreConstraintsViolation: false);

        var client = context.GetClient();

        await client.EnqueueAsync(queueName, payload);
        await context.WaitForMetricsAsync(queueName, m => m.MessageCount == 1);
        await client.EnqueueAsync(queueName, payload);
        await context.WaitForMetricsAsync(queueName, m => m.MessageCount == 2);
        await client.EnqueueAsync(queueName, payload);
        await context.WaitForMetricsAsync(queueName, m => m.BufferMessageCount == 1);

        var exception = await Should.ThrowAsync<EdgeClientException>(() => client.EnqueueAsync(queueName, payload));

        exception.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var stats = await client.GetMetricsAsync(queueName);

        stats.MessageCount.ShouldBe((ulong) 2);
    }

    [Theory]
    [InlineData(QueueStoreMode.InMemory)]
    [InlineData(QueueStoreMode.FileSystem)]
    public async Task Enqueue_MaximumSizeReached_ModeSetToFail_Throws(QueueStoreMode storeMode)
    {
        const string queueName = "default";
        const string payload = "hallo";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(
            storeMode: storeMode,
            maxMessagesStoreSizeBytes: 10,
            maxMessagesBufferSizeBytes: 5,
            ignoreConstraintsViolation: false);

        var client = context.GetClient();

        await client.EnqueueAsync(queueName, payload);
        await context.WaitForMetricsAsync(queueName, m => m.MessageCount == 1);
        await client.EnqueueAsync(queueName, payload);
        await context.WaitForMetricsAsync(queueName, m => m.MessageCount == 2);
        await client.EnqueueAsync(queueName, payload);
        await context.WaitForMetricsAsync(queueName, m => m.BufferMessageCount == 1);

        var exception = await Should.ThrowAsync<EdgeClientException>(() => client.EnqueueAsync(queueName, payload));

        exception.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var stats = await client.GetMetricsAsync(queueName);

        stats.MessageCount.ShouldBe((ulong) 2);
    }

    [Fact]
    public async Task Enqueue_KeyNotProvided_NotAuthorized_Throws()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(apiKey: "test-key");

        var client = context.GetClient();

        var exception = await Should.ThrowAsync<EdgeClientException>(() => client.EnqueueAsync(queueName, "test"));

        exception.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Enqueue_KeyIsInvalid_NotAuthorized_Throws()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        var clientConfig = new EdgeMqClientConfiguration { ApiKey = "test-key-1" };

        context.DeclareVariables(apiKey: "test-key");

        var client = context.GetClient(clientConfig);

        var exception = await Should.ThrowAsync<EdgeClientException>(() => client.EnqueueAsync(queueName, "test"));

        exception.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Enqueue_KeyIsValid_Authorized()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        var clientConfig = new EdgeMqClientConfiguration { ApiKey = "test-key" };

        context.DeclareVariables(apiKey: "test-key");

        var client = context.GetClient(clientConfig);

        await client.EnqueueAsync(queueName, "test");
    }

    [Fact]
    public async Task GetMetrics_MessagesAdded_MessageDequeued_MetricsMatch()
    {
        const string queueName = "default";
        const string payload = "hallo";

        using var context = new EdgeMqApiTestsContext();
        var client = context.GetClient();
        var timeOut = TimeSpan.FromSeconds(5);
        var token = CancellationToken.None;

        await client.EnqueueAsync(queueName, payload, token);
        await client.EnqueueAsync(queueName, payload, token);
        await client.EnqueueAsync(queueName, payload, token);
        await Task.Delay(TimeSpan.FromSeconds(1), token);

        var statsQueue = await client.GetMetricsAsync(queueName, token);

        await client.DequeueAsync(queueName, batchSize: 100, timeOut, messages =>
        {
            messages.Length.ShouldBe(3);

            return Task.CompletedTask;

        }, token);

        var statsDequeue = await client.GetMetricsAsync(queueName, token);

        statsQueue.MessagesInPerSecond.ShouldBeGreaterThanOrEqualTo(3);
        statsDequeue.MessagesOutPerSecond.ShouldBeGreaterThanOrEqualTo(3);
    }

    [Theory]
    [InlineData(QueueStoreMode.InMemory)]
    [InlineData(QueueStoreMode.FileSystem)]
    public async Task GetQueues_StoreModeProvided_StoreModeMatches(QueueStoreMode storeMode)
    {
        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(storeMode: storeMode);

        var client = context.GetClient();
        var queues = await client.GetQueuesAsync();

        queues.Queues.Single().StoreMode.ShouldBe(storeMode.ToString());
    }

    [Theory]
    [InlineData("Fail", QueueApiFailureMode.Fail)]
    [InlineData("Ignore", QueueApiFailureMode.Ignore)]
    [InlineData("fail", QueueApiFailureMode.Fail)]
    [InlineData("", QueueApiFailureMode.Ignore)]
    [InlineData("nonsense", QueueApiFailureMode.Ignore)]
    [InlineData("ThrowException", QueueApiFailureMode.Ignore)]
    public void ReadFromEnvironment_StoreFailureMode_Parsed(string value, QueueApiFailureMode expected)
    {
        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables();
        context.DeclareStoreFailureMode(value);

        var configuration = EdgeMqServerConfiguration.ReadFromEnvironment();

        configuration.StoreFailureMode.ShouldBe(expected);
    }

    [Theory]
    [InlineData("", new string[0])]
    [InlineData("http://dashboard.test", new[] { "http://dashboard.test" })]
    [InlineData(" http://a.test , http://b.test ,, ", new[] { "http://a.test", "http://b.test" })]
    public void ReadFromEnvironment_CorsOrigins_Parsed(string value, string[] expected)
    {
        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables();
        context.DeclareCorsOrigins(value);

        var configuration = EdgeMqServerConfiguration.ReadFromEnvironment();

        configuration.CorsOrigins.ShouldBe(expected);
    }

    [Fact]
    public void ReadFromEnvironment_PathNotSet_DefaultRootPathUsed()
    {
        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables();
        context.RemovePath();

        var configuration = EdgeMqServerConfiguration.ReadFromEnvironment();

        configuration.Path.ShouldBe(Constants.DefaultRootPath);
    }

    [Fact]
    public void Start_StrictMode_StorePathUnusable_ServerFailsToStart()
    {
        var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(storeMode: QueueStoreMode.FileSystem, storeFailureMode: QueueApiFailureMode.Fail);
        context.BlockStorePath();

        var exception = ExceptionsHelper.RecordException(() => context.GetClient());

        exception.ShouldNotBeNull();

        ExceptionsHelper.Flatten(exception).OfType<EdgeQueueFaultedException>().ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Start_IgnoreMode_StorePathUnusable_ServerStartsAndReportsErrors()
    {
        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(storeMode: QueueStoreMode.FileSystem, storeFailureMode: QueueApiFailureMode.Ignore);
        context.BlockStorePath();

        var client = context.GetClient();
        var metrics = await context.WaitForMetricsAsync("default", m => m.ProcessingErrors > 0);

        client.ShouldNotBeNull();
        metrics.IsFaulted.ShouldBeFalse();
        metrics.ProcessingErrors.ShouldBeGreaterThan((ulong) 0);
    }

    [Fact]
    public async Task Enqueue_StrictMode_StoreFails_QueueFaultedAndReturns503()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(storeMode: QueueStoreMode.FileSystem, storeFailureMode: QueueApiFailureMode.Fail);

        var client = context.GetClient();

        context.BreakQueueDirectory(queueName);

        var accepted = await client.EnqueueAsync(queueName, "first");
        var metrics = await context.WaitForMetricsAsync(queueName, m => m.IsFaulted);
        var exception = await Should.ThrowAsync<EdgeClientException>(() => client.EnqueueAsync(queueName, "second"));

        accepted.Added.ShouldBeTrue();
        metrics.IsFaulted.ShouldBeTrue();
        metrics.ProcessingErrors.ShouldBe((ulong) 1);
        metrics.BufferMessageCount.ShouldBe((ulong) 1);
        exception.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task Enqueue_IgnoreMode_StoreFailsThenRecovers_MessageIsNotLost()
    {
        const string queueName = "default";

        using var context = new EdgeMqApiTestsContext();

        context.DeclareVariables(storeMode: QueueStoreMode.FileSystem, storeFailureMode: QueueApiFailureMode.Ignore);

        var client = context.GetClient();

        context.BreakQueueDirectory(queueName);

        await client.EnqueueAsync(queueName, "survivor");
        await context.WaitForMetricsAsync(queueName, m => m.ProcessingErrors > 0);

        context.RepairQueueDirectory(queueName);

        var metrics = await context.WaitForMetricsAsync(queueName, m => m.MessageCount == 1);
        var messages = await client.DequeueAsync(queueName, batchSize: 10);

        metrics.IsFaulted.ShouldBeFalse();
        metrics.BufferMessageCount.ShouldBe((ulong) 0);
        messages.Select(m => m.Payload).ShouldBe(["survivor"]);
    }

    private sealed class EdgeMqApiTestsContext : IDisposable
    {
        private const EnvironmentVariableTarget EdgeTarget = EnvironmentVariableTarget.Process;
        private readonly string _storePath = Path.Combine(Path.GetTempPath(), "edgemq-tests", Guid.NewGuid().ToString("N"));
        private IEdgeMqClient? _client;
        private HttpClient? _httpClient;

        internal IEdgeMqClient GetClient()
        {
            return GetClient(EdgeMqClientConfiguration.Empty);
        }

        internal IEdgeMqClient GetClient(EdgeMqClientConfiguration configuration)
        {
            var application = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder => { builder.ConfigureServices(_ => { }); });

            _httpClient = application.CreateClient();
            _client = new EdgeMqClient(_httpClient, configuration);

            return _client;
        }

        internal async Task<(HttpStatusCode StatusCode, string? ContentType)> SendRawAsync(string method, string url)
        {
            if (_httpClient is null)
            {
                throw new InvalidOperationException();
            }

            using var request = new HttpRequestMessage(new HttpMethod(method), url);

            if (method == "POST")
            {
                request.Content = new StringContent("hallo");
            }

            using var response = await _httpClient.SendAsync(request);

            return (response.StatusCode, response.Content.Headers.ContentType?.MediaType);
        }

        internal async Task EnqueueRawAsync(string queueName, string payload, params (string Name, string Value)[] headers)
        {
            if (_httpClient is null)
            {
                throw new InvalidOperationException();
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/queues/{queueName}");

            request.Content = new StringContent(payload);

            foreach (var (name, value) in headers)
            {
                request.Headers.Add(name, value);
            }

            using var response = await _httpClient.SendAsync(request);

            response.EnsureSuccessStatusCode();
        }

        internal void DeclareVariables(
            string queues = "default",
            string apiKey = "",
            byte maxMessageCount = 10,
            byte maxMessagesStoreSizeBytes = 200,
            byte maxBufferMessageCount = 5,
            byte maxMessagesBufferSizeBytes = 100,
            byte maxPayloadSize = 10,
            bool ignoreConstraintsViolation = true,
            QueueStoreMode storeMode = QueueStoreMode.InMemory,
            QueueApiFailureMode storeFailureMode = QueueApiFailureMode.Ignore)
        {
            var constraintMode = ignoreConstraintsViolation
                ? QueueApiConstraintsMode.Ignore
                : QueueApiConstraintsMode.Fail;

            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqQueues, queues, EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqApiKey, apiKey, EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqMaxMessageCount, maxMessageCount.ToString(), EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqMaxMessageSizeBytes, maxMessagesStoreSizeBytes.ToString(), EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqMaxBufferMessageSizeBytes, maxMessagesBufferSizeBytes.ToString(), EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqMaxBufferMessageCount, maxBufferMessageCount.ToString(), EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqMaxPayloadSizeBytes, maxPayloadSize.ToString(), EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqConstraintsMode, constraintMode.ToString(), EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqStoreMode, storeMode.ToString(), EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqPath, _storePath, EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqStoreFailureMode, storeFailureMode.ToString(), EdgeTarget);
        }

        internal void DeclareCorsOrigins(string origins)
        {
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqCorsOrigins, origins, EdgeTarget);
        }

        internal async Task<string?> GetAllowedOriginAsync(string url, string origin)
        {
            if (_httpClient is null)
            {
                throw new InvalidOperationException();
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, url);

            request.Headers.Add("Origin", origin);

            using var response = await _httpClient.SendAsync(request);

            return response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values) ? values.Single() : null;
        }

        internal async Task<(string? AllowedOrigin, string AllowedHeaders)> PreflightAsync(string url, string origin, string method, string headers)
        {
            if (_httpClient is null)
            {
                throw new InvalidOperationException();
            }

            using var request = new HttpRequestMessage(HttpMethod.Options, url);

            request.Headers.Add("Origin", origin);
            request.Headers.Add("Access-Control-Request-Method", method);
            request.Headers.Add("Access-Control-Request-Headers", headers);

            using var response = await _httpClient.SendAsync(request);

            var allowedOrigin = response.Headers.TryGetValues("Access-Control-Allow-Origin", out var origins) ? origins.Single() : null;
            var allowedHeaders = response.Headers.TryGetValues("Access-Control-Allow-Headers", out var values) ? string.Join(",", values).ToLowerInvariant() : string.Empty;

            return (allowedOrigin, allowedHeaders);
        }

        internal void RemovePath()
        {
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqPath, null, EdgeTarget);
        }

        internal void DeclareStoreFailureMode(string value)
        {
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqStoreFailureMode, value, EdgeTarget);
        }

        internal void BlockStorePath()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_storePath)!);
            File.WriteAllText(_storePath, "not a directory");
        }

        internal void BreakQueueDirectory(string queueName)
        {
            var queuePath = Path.Combine(_storePath, queueName);

            Directory.Delete(queuePath, recursive: true);
            File.WriteAllText(queuePath, "not a directory");
        }

        internal void RepairQueueDirectory(string queueName)
        {
            var queuePath = Path.Combine(_storePath, queueName);

            File.Delete(queuePath);
            Directory.CreateDirectory(queuePath);
        }

        internal async Task<QueueMetrics> WaitForMetricsAsync(string queueName, Func<QueueMetrics, bool> condition)
        {
            if (_client is null)
            {
                throw new InvalidOperationException();
            }

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            var metrics = await _client.GetMetricsAsync(queueName, CancellationToken.None);

            while (!condition(metrics) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
                metrics = await _client.GetMetricsAsync(queueName, CancellationToken.None);
            }

            condition(metrics).ShouldBeTrue();

            return metrics;
        }

        internal async Task<ImmutableArray<QueueRawMessage>> PeekUntilPeekedAsync(string queueName, int batchSize)
        {
            if (_client is null)
            {
                throw new InvalidOperationException();
            }

            using var tokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var messages = new List<QueueRawMessage>();

            while (messages.Count == 0 && !tokenSource.IsCancellationRequested)
            {
                messages = (await _client.PeekAsync(queueName, batchSize, CancellationToken.None)).ToList();

                if (messages.Count == 0)
                {
                    await Task.Delay(20);
                }
            }

            return messages.ToImmutableArray();
        }

        private static void RemoveVariables()
        {
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqApiKey, string.Empty, EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqQueues, string.Empty, EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqMaxMessageCount, string.Empty, EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqMaxMessageSizeBytes, string.Empty, EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqMaxBufferMessageSizeBytes, string.Empty, EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqMaxBufferMessageCount, string.Empty, EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqMaxPayloadSizeBytes, string.Empty, EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqConstraintsMode, string.Empty, EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqStoreMode, string.Empty, EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqPath, string.Empty, EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqStoreFailureMode, string.Empty, EdgeTarget);
            Environment.SetEnvironmentVariable(EdgeMqServerConfiguration.EdgeMqCorsOrigins, string.Empty, EdgeTarget);
        }

        public void Dispose()
        {
            RemoveVariables();

            try
            {
                if (File.Exists(_storePath))
                {
                    File.Delete(_storePath);
                }

                if (Directory.Exists(_storePath))
                {
                    Directory.Delete(_storePath, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }
    }
}