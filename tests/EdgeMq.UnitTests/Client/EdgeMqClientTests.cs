using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Client;
using EdgeMq.Client.Exceptions;
using Shouldly;
using Xunit;

namespace EdgeMq.UnitTests.Client;

public sealed class EdgeMqClientTests
{
    [Fact]
    public async Task Enqueue_WithHeaders_HeadersSentOnlyWithThatMessage()
    {
        var context = new EdgeMqClientTestsContext();
        var client = context.GetClient();

        await client.EnqueueAsync("queue", "first", new Dictionary<string, string> { { "origin", "plc-1" } });
        await client.EnqueueAsync("queue", "second");

        context.Requests[0].Headers.ShouldContainKeyAndValue("X-EdgeMq-origin", "plc-1");
        context.Requests[1].Headers.Keys.ShouldNotContain("X-EdgeMq-origin");
    }

    [Fact]
    public async Task Enqueue_WithHeaders_SharedHttpClientNotChanged()
    {
        var context = new EdgeMqClientTestsContext();
        var client = context.GetClient(apiKey: "key");

        await client.EnqueueAsync("queue", "payload", new Dictionary<string, string> { { "origin", "plc-1" } });

        context.HttpClient.DefaultRequestHeaders.ShouldBeEmpty();
    }

    [Fact]
    public async Task TwoClientsOnOneHttpClient_EachSendsOnlyItsOwnApiKey()
    {
        var context = new EdgeMqClientTestsContext();
        var first = context.GetClient(apiKey: "first-key");
        var second = context.GetClient(apiKey: "second-key");

        await first.EnqueueAsync("queue", "payload");
        await second.EnqueueAsync("queue", "payload");

        context.Requests[0].Headers["X-Api-Key"].ShouldBe("first-key");
        context.Requests[1].Headers["X-Api-Key"].ShouldBe("second-key");
    }

    [Fact]
    public async Task Enqueue_InParallelWithDifferentHeaders_EachMessageKeepsItsOwnHeaders()
    {
        var context = new EdgeMqClientTestsContext();
        var client = context.GetClient();

        await Task.WhenAll(Enumerable.Range(0, 50).Select(i =>
            client.EnqueueAsync("queue", $"payload-{i}", new Dictionary<string, string> { { "index", $"{i}" } })));

        context.Requests.Count.ShouldBe(50);
        context.Requests.ShouldAllBe(r => r.Headers["X-EdgeMq-index"] == r.Body.Replace("payload-", string.Empty));
    }

    [Fact]
    public async Task Peek_ServerRejects_ThrowsWithStatusCode()
    {
        var context = new EdgeMqClientTestsContext { StatusCode = HttpStatusCode.Unauthorized };
        var client = context.GetClient();

        var exception = await Should.ThrowAsync<EdgeClientException>(() => client.PeekAsync("queue", 10));

        exception.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Enqueue_TokenCancelled_Throws()
    {
        var context = new EdgeMqClientTestsContext();
        var client = context.GetClient();
        using var cancellation = new CancellationTokenSource();

        await cancellation.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => client.EnqueueAsync("queue", "payload", cancellation.Token));
    }

    [Fact]
    public async Task Peek_TokenCancelledWhileWaitingForServer_Throws()
    {
        var context = new EdgeMqClientTestsContext { ResponseDelay = TimeSpan.FromSeconds(5) };
        var client = context.GetClient();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Should.ThrowAsync<OperationCanceledException>(() => client.PeekAsync("queue", 10, cancellation.Token));
    }

    [Fact]
    public async Task Enqueue_NoApiKeyConfigured_ApiKeyHeaderNotSent()
    {
        var context = new EdgeMqClientTestsContext();
        var client = context.GetClient();

        await client.EnqueueAsync("queue", "payload");

        context.Requests[0].Headers.Keys.ShouldNotContain("X-Api-Key");
    }

    private sealed class EdgeMqClientTestsContext
    {
        private readonly RecordingHandler _handler;

        public EdgeMqClientTestsContext()
        {
            _handler = new RecordingHandler(this);
            HttpClient = new HttpClient(_handler) { BaseAddress = new Uri("http://edgemq.test") };
        }

        public HttpClient HttpClient { get; }

        public HttpStatusCode StatusCode { get; init; } = HttpStatusCode.OK;

        public TimeSpan ResponseDelay { get; init; } = TimeSpan.Zero;

        public List<RecordedRequest> Requests => _handler.Recorded.OrderBy(r => r.Order).ToList();

        public IEdgeMqClient GetClient()
        {
            return new EdgeMqClient(HttpClient);
        }

        public IEdgeMqClient GetClient(string apiKey)
        {
            return new EdgeMqClient(HttpClient, new EdgeMqClientConfiguration { ApiKey = apiKey });
        }

        private sealed class RecordingHandler(EdgeMqClientTestsContext context) : HttpMessageHandler
        {
            private int _order;

            public ConcurrentBag<RecordedRequest> Recorded { get; } = [];

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var order = Interlocked.Increment(ref _order);
                var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
                var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value));

                Recorded.Add(new RecordedRequest(order, headers, body));

                await Task.Delay(context.ResponseDelay, cancellationToken);

                var json = request.Method == HttpMethod.Post ? """{"added":true}""" : "[]";

                return new HttpResponseMessage(context.StatusCode)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }
        }
    }

    private sealed record RecordedRequest(int Order, Dictionary<string, string> Headers, string Body);
}