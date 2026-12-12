using System;
using System.Linq;
using System.Text;
using System.Net.Mime;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using EdgeMq.Model;
using EdgeMq.Client.Exceptions;

namespace EdgeMq.Client;

public sealed class EdgeMqClient : IEdgeMqClient
{
    private const string EdgeHeaderPrefix = "X-EdgeMq-";
    private const string EdgeQueueUrlRoot = "/v1/queues";
    private const string EdgeApiKeyHeader = "X-Api-Key";

    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;

    public EdgeMqClient(HttpClient httpClient) : this(httpClient, EdgeMqClientConfiguration.Empty) { }

    public EdgeMqClient(HttpClient httpClient, EdgeMqClientConfiguration configuration)
    {
        _httpClient = httpClient;
        _apiKey = configuration.ApiKey;
    }

    public Task<QueueServer> GetQueuesAsync()
    {
        return GetQueuesAsync(CancellationToken.None);
    }

    public async Task<QueueServer> GetQueuesAsync(CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, EdgeQueueUrlRoot);

        return await SendAsync<QueueServer>(request, cancellationToken);
    }

    public Task<QueueMetrics> GetMetricsAsync(string queueName)
    {
        return GetMetricsAsync(queueName, CancellationToken.None);
    }

    public async Task<QueueMetrics> GetMetricsAsync(string queueName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);

        using var request = CreateRequest(HttpMethod.Get, $"{EdgeQueueUrlRoot}/{queueName}/stats");

        return await SendAsync<QueueMetrics>(request, cancellationToken);
    }

    public Task<QueueEnqueueResult> EnqueueAsync(string queueName, string payload)
    {
        return EnqueueAsync(queueName, payload, CancellationToken.None);
    }

    public Task<QueueEnqueueResult> EnqueueAsync(string queueName, string payload, CancellationToken cancellationToken)
    {
        return EnqueueAsync(queueName, payload, ReadOnlyDictionary<string, string>.Empty, cancellationToken);
    }

    public Task<QueueEnqueueResult> EnqueueAsync(string queueName, string payload, IReadOnlyDictionary<string, string> headers)
    {
        return EnqueueAsync(queueName, payload, headers, CancellationToken.None);
    }

    public async Task<QueueEnqueueResult> EnqueueAsync(string queueName, string payload, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);

        using var request = CreateRequest(HttpMethod.Post, $"{EdgeQueueUrlRoot}/{queueName}");

        request.Content = new StringContent(payload, Encoding.UTF8, MediaTypeNames.Text.Plain);

        foreach (var header in headers)
        {
            request.Headers.Add($"{EdgeHeaderPrefix}{header.Key}", header.Value);
        }

        return await SendAsync<QueueEnqueueResult>(request, cancellationToken);
    }

    public Task AcknowledgeAsync(string queueName, Guid batchId)
    {
        return AcknowledgeAsync(queueName, batchId, CancellationToken.None);
    }

    public async Task AcknowledgeAsync(string queueName, Guid batchId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);

        using var request = CreateRequest(HttpMethod.Patch, $"{EdgeQueueUrlRoot}/{queueName}?batchId={batchId}");
        using var response = await SendAsync(request, cancellationToken);
    }

    public Task<ImmutableArray<QueueRawMessage>> PeekAsync(string queueName, int batchSize)
    {
        return PeekAsync(queueName, batchSize, CancellationToken.None);
    }

    public async Task<ImmutableArray<QueueRawMessage>> PeekAsync(string queueName, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        using var request = CreateRequest(HttpMethod.Get, $"{EdgeQueueUrlRoot}/{queueName}/peek?batchSize={batchSize}");
        var messages = await SendAsync<IEnumerable<QueueRawMessage>>(request, cancellationToken);

        return messages.ToImmutableArray();
    }

    public Task<ImmutableArray<QueueRawMessage>> DequeueAsync(string queueName, int batchSize)
    {
        return DequeueAsync(queueName, batchSize, CancellationToken.None);
    }

    public async Task<ImmutableArray<QueueRawMessage>> DequeueAsync(string queueName, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        using var request = CreateRequest(HttpMethod.Get, $"{EdgeQueueUrlRoot}/{queueName}?batchSize={batchSize}");
        var messages = await SendAsync<IEnumerable<QueueRawMessage>>(request, cancellationToken);

        return messages.ToImmutableArray();
    }

    public async Task DequeueAsync(
        string queueName,
        int batchSize,
        TimeSpan timeOut,
        Func<ImmutableArray<QueueRawMessage>, Task> process,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeOut, TimeSpan.Zero);

        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            var messages = await PeekAsync(queueName, batchSize, cancellationToken);

            await Task.Run(() => process(messages), CancellationToken.None).WaitAsync(timeOut, cancellationToken);

            if (messages.Length == 0)
            {
                return;
            }

            var batchId = messages.First().BatchId;

            await AcknowledgeAsync(queueName, batchId, cancellationToken);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);

        if (!string.IsNullOrEmpty(_apiKey))
        {
            request.Headers.Add(EdgeApiKeyHeader, _apiKey);
        }

        return request;
    }

    private async Task<T> SendAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(request, cancellationToken);

        var result = await response.Content.ReadFromJsonAsync<T>(cancellationToken);

        return result ?? throw new EdgeClientException("Invalid response content");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await _httpClient.SendAsync(request, cancellationToken);

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        response.Dispose();

        throw new EdgeClientException("Invalid response status", response.StatusCode);
    }
}