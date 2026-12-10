using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Client;
using Shouldly;
using Xunit;

namespace EdgeMq.UnitTests.Client;

public sealed class EdgeMqClientCompatibilityTests
{
    private const string MetricsFromOlderServer = """
        {
            "name": "default",
            "messageCount": 3,
            "maxMessageCount": 10,
            "messagesSizeBytes": 12,
            "maxMessagesSizeBytes": 200,
            "bufferMessageCount": 0,
            "maxBufferMessageCount": 5,
            "bufferMessagesSizeBytes": 0,
            "maxBufferMessagesSizeBytes": 100,
            "processedMessages": 7,
            "messagesInPerSecond": 0,
            "messagesOutPerSecond": 0,
            "bufferMessagesSizePressure": 0,
            "bufferMessageCountPressure": 0,
            "messageCountPressure": 0.3,
            "messagesSizePressure": 0.06
        }
        """;

    [Fact]
    public async Task GetMetrics_OlderServerWithoutFailureFields_MetricsReadWithDefaults()
    {
        var client = new EdgeMqClient(new HttpClient(new StaticJsonHandler(MetricsFromOlderServer))
        {
            BaseAddress = new Uri("http://localhost")
        });

        var metrics = await client.GetMetricsAsync("default");

        metrics.MessageCount.ShouldBe((ulong) 3);
        metrics.ProcessedMessages.ShouldBe((ulong) 7);
        metrics.ProcessingErrors.ShouldBe((ulong) 0);
        metrics.IsFaulted.ShouldBeFalse();
    }

    private sealed class StaticJsonHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
