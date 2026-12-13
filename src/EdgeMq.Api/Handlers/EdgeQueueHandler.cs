using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Immutable;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using EdgeMq.Api.Configuration;
using EdgeMq.Model;
using EdgeMq.Service;
using EdgeMq.Service.Exceptions;
using EdgeMq.Service.Model;

namespace EdgeMq.Api.Handlers;

public sealed class EdgeQueueHandler : IEdgeQueueHandler
{
    private const string EdgeHeaderPrefix = "X-EdgeMq-";
    private const int EdgePayloadReadBufferSize = 16384;

    private readonly EdgeMqServerConfiguration _configuration;
    private readonly QueueManager _queueManager;
    private readonly TimeProvider _timeProvider;
    private readonly DateTimeOffset _started;

    public EdgeQueueHandler(QueueManager queueManager, EdgeMqServerConfiguration configuration, TimeProvider timeProvider)
    {
        _queueManager = queueManager;
        _configuration = configuration;
        _timeProvider = timeProvider;
        _started = timeProvider.GetUtcNow();
    }

    public async Task<IResult> AcknowledgeAsync(string queueName, string apiKey, Guid batchId)
    {
        if (IsNotAuthorized(apiKey, out var authResult))
        {
            return authResult;
        }

        if (!_queueManager.TryGetQueue(queueName, out var queue))
        {
            return QueueNotFound(queueName);
        }

        try
        {
            await queue.AcknowledgeAsync(batchId, CancellationToken.None);
        }
        catch (EdgeQueueAcknowledgeException exception)
        {
            return Results.Problem(detail: exception.Message, statusCode: StatusCodes.Status409Conflict);
        }

        return Results.NoContent();
    }

    public async Task<IResult> EnqueueAsync(HttpRequest request, string queueName, string apiKey)
    {
        if (IsNotAuthorized(apiKey, out var authResult))
        {
            return authResult;
        }

        if (!_queueManager.TryGetQueue(queueName, out var queue))
        {
            return QueueNotFound(queueName);
        }

        var payload = await ReadPayloadAsync(request.Body);

        if (payload is null)
        {
            return NotAdded();
        }

        var headers = request.Headers
            .Where(h => h.Key.StartsWith(EdgeHeaderPrefix, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(h => h.Key[EdgeHeaderPrefix.Length..], h => h.Value.FirstOrDefault() ?? string.Empty);

        bool added;

        try
        {
            added = await queue.EnqueueAsync(payload, headers, CancellationToken.None);
        }
        catch (EdgeQueueFaultedException)
        {
            return Results.Problem(detail: $"The queue {queueName} is faulted and does not accept messages.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        return added
            ? Results.Ok(new QueueEnqueueResult(Added: true))
            : NotAdded();
    }

    private async Task<string?> ReadPayloadAsync(Stream body)
    {
        using var payload = new MemoryStream();
        var buffer = new byte[EdgePayloadReadBufferSize];
        int read;

        while ((read = await body.ReadAsync(buffer)) > 0)
        {
            if ((ulong) (payload.Length + read) > _configuration.MaxPayloadSizeBytes)
            {
                return null;
            }

            payload.Write(buffer, 0, read);
        }

        payload.Position = 0;

        using var reader = new StreamReader(payload, encoding: Encoding.UTF8, detectEncodingFromByteOrderMarks: false);

        return await reader.ReadToEndAsync();
    }

    private IResult NotAdded()
    {
        return _configuration.ConstraintsMode == QueueApiConstraintsMode.Fail
            ? Results.UnprocessableEntity()
            : Results.Ok(new QueueEnqueueResult(Added: false));
    }

    public async Task<IResult> DequeueAsync(string queueName, string apiKey, int batchSize)
    {
        if (IsNotAuthorized(apiKey, out var authResult))
        {
            return authResult;
        }

        if (!_queueManager.TryGetQueue(queueName, out var queue))
        {
            return QueueNotFound(queueName);
        }

        if (batchSize <= 0)
        {
            return BatchSizeNotPositive(batchSize);
        }

        var messages = await queue.DequeueAsync(batchSize: (uint) batchSize, CancellationToken.None);

        return Results.Ok(ToRawMessages(messages));
    }

    public async Task<IResult> PeekAsync(string queueName, string apiKey, int batchSize)
    {
        if (IsNotAuthorized(apiKey, out var authResult))
        {
            return authResult;
        }

        if (!_queueManager.TryGetQueue(queueName, out var queue))
        {
            return QueueNotFound(queueName);
        }

        if (batchSize <= 0)
        {
            return BatchSizeNotPositive(batchSize);
        }

        var messages = await queue.PeekAsync(batchSize: (uint) batchSize, CancellationToken.None);

        return Results.Ok(ToRawMessages(messages));
    }

    public Task<IResult> GetMetricsAsync(string queueName)
    {
        var result = _queueManager.TryGetQueue(queueName, out var queue)
            ? Results.Ok(GetQueueMetrics(queue))
            : QueueNotFound(queueName);

        return Task.FromResult(result);
    }

    public Task<IResult> GetQueuesAsync()
    {
        var queues = _queueManager.Queues
            .Select(queue => new Queue
            {
                Name = queue.Name,
                StoreMode = queue.Configuration.IsInMemory ? "InMemory" : "FileSystem",
                Metrics = GetQueueMetrics(queue)
            })
            .ToImmutableArray();

        var result = new QueueServer
        {
            Queues = queues, UptimeSeconds = (ulong) Math.Round((_timeProvider.GetUtcNow() - _started).TotalSeconds, 0),
            ConstraintsViolationMode = _configuration.ConstraintsMode.ToString(),
            Version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? string.Empty
        };

        return Task.FromResult(Results.Ok(result));
    }

    private static IResult QueueNotFound(string queueName)
    {
        return Results.Problem(detail: $"The queue {queueName} does not exist.", statusCode: StatusCodes.Status404NotFound);
    }

    private static IResult BatchSizeNotPositive(int batchSize)
    {
        return Results.Problem(detail: $"The batch size must be positive, but was {batchSize}.", statusCode: StatusCodes.Status400BadRequest);
    }

    private static ImmutableArray<QueueRawMessage> ToRawMessages(ImmutableArray<Message> messages)
    {
        return messages.Select(s => new QueueRawMessage
        {
            Id = s.Id,
            BatchId = s.BatchId,
            Payload = s.Payload,
            Headers = s.Headers
        }).ToImmutableArray();
    }

    private static QueueMetrics GetQueueMetrics(IEdgeQueue queue)
    {
        return new QueueMetrics
        {
            Name = queue.Name,
            MessageCount = queue.Metrics.MessageCount,
            MaxMessageCount = queue.Metrics.MaxMessageCount,
            MessagesSizeBytes = queue.Metrics.MessageSizeBytes,
            ProcessedMessages = queue.Metrics.ProcessedMessages,
            MaxMessagesSizeBytes = queue.Metrics.MaxMessageSizeBytes,
            BufferMessageCount = queue.Metrics.BufferMessageCount,
            MaxBufferMessageCount = queue.Metrics.MaxBufferMessageCount,
            BufferMessagesSizeBytes = queue.Metrics.BufferMessageSizeBytes,
            MaxBufferMessagesSizeBytes = queue.Metrics.MaxBufferMessageSizeBytes,
            MessageCountPressure = SafeDivide(queue.Metrics.MessageCount, queue.Metrics.MaxMessageCount),
            MessagesSizePressure = SafeDivide(queue.Metrics.MessageSizeBytes, queue.Metrics.MaxMessageSizeBytes),
            BufferMessageCountPressure = SafeDivide(queue.Metrics.BufferMessageCount, queue.Metrics.MaxBufferMessageCount),
            BufferMessagesSizePressure = SafeDivide(queue.Metrics.BufferMessageSizeBytes, queue.Metrics.MaxBufferMessageSizeBytes),
            MessagesInPerSecond = queue.Metrics.MessagesInPerSecond,
            MessagesOutPerSecond = queue.Metrics.MessagesOutPerSecond,
            ProcessingErrors = queue.Metrics.ProcessingErrors,
            IsFaulted = queue.Metrics.IsFaulted,
            CorruptedMessages = queue.Metrics.CorruptedMessages,
            DroppedMessages = queue.Metrics.DroppedMessages,
        };
    }

    private bool IsNotAuthorized(string apiKey, out IResult notAuthorizedResult)
    {
        notAuthorizedResult = Results.NoContent();

        if (string.IsNullOrWhiteSpace(_configuration.ApiKey))
        {
            return false;
        }

        var notAuthorized = !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(_configuration.ApiKey), Encoding.UTF8.GetBytes(apiKey));

        if (notAuthorized)
        {
            notAuthorizedResult = Results.Unauthorized();
        }

        return notAuthorized;
    }

    private static double SafeDivide(ulong value, ulong max)
    {
        if (max == 0 || value == 0)
        {
            return 0d;
        }

        return value / (double) max;
    }
}