using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Api.Configuration;
using EdgeMq.Client;
using EdgeMq.Model;
using EdgeMq.UnitTests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace EdgeMq.UnitTests.Api;

internal sealed class EdgeMqApiTestsContext : IDisposable
{
    private const EnvironmentVariableTarget EdgeTarget = EnvironmentVariableTarget.Process;
    private readonly string _storePath = Path.Combine(Path.GetTempPath(), "edgemq-tests", Guid.NewGuid().ToString("N"));
    private IEdgeMqClient? _client;
    private HttpClient? _httpClient;
    private readonly RequestBodyCounter _requestBody = new();
    private readonly ManualTimeProvider _clock = new();

    internal IEdgeMqClient GetClient()
    {
        return GetClient(EdgeMqClientConfiguration.Empty);
    }

    internal void AdvanceClock(TimeSpan duration)
    {
        _clock.Advance(duration);
    }

    internal IEdgeMqClient GetClient(EdgeMqClientConfiguration configuration)
    {
        var application = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.ConfigureServices(services => services
                .AddSingleton<IStartupFilter>(_requestBody)
                .AddSingleton<TimeProvider>(_clock)));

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

    internal async Task<(HttpStatusCode StatusCode, long BytesRead)> EnqueueLargeBodyAsync(string queueName, int bodySizeBytes, string apiKey = "")
    {
        if (_httpClient is null)
        {
            throw new InvalidOperationException();
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/queues/{queueName}");

        request.Content = new ByteArrayContent(new byte[bodySizeBytes]);

        if (!string.IsNullOrEmpty(apiKey))
        {
            request.Headers.Add("X-Api-Key", apiKey);
        }

        using var response = await _httpClient.SendAsync(request);

        return (response.StatusCode, _requestBody.BytesRead);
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

    internal Exception? RecordStartException()
    {
        return ExceptionsHelper.RecordException(() => GetClient());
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