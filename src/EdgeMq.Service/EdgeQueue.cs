using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using EdgeMq.Infra.Metrics;
using EdgeMq.Service.Input;
using EdgeMq.Service.Store;
using EdgeMq.Service.Model;
using EdgeMq.Service.Validation;
using EdgeMq.Service.Exceptions;
using EdgeMq.Service.Configuration;

namespace EdgeMq.Service;

public sealed class EdgeQueue : IEdgeQueue
{
    private readonly List<Message> _peekedMessages = [];
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private readonly EventsPerInterval _messagesOut = new();
    private readonly EventsPerInterval _messagesIn = new();
    private readonly EdgeQueueConfiguration _configuration;
    private readonly InputBuffer _inputBuffer;
    private readonly CancellationTokenSource _stopSource = new();
    private readonly IMessageStore _messageStore;
    private readonly ILogger _logger;
    private Task _processingTask = Task.CompletedTask;
    private Exception? _fault;
    private Guid _currentBatchId = Guid.Empty;
    private ulong _processedMessages;
    private ulong _processingErrors;
    private ulong _droppedMessages;
    private int _isStarted;

    public EdgeQueue(
        InputBuffer inputBuffer,
        IMessageStore messageStore,
        EdgeQueueConfiguration configuration)
        : this(inputBuffer, messageStore, configuration, NullLogger<EdgeQueue>.Instance) {}

    public EdgeQueue(
        InputBuffer inputBuffer,
        IMessageStore messageStore,
        EdgeQueueConfiguration configuration,
        ILogger<EdgeQueue> logger)
    {
        if (!Validations.IsConfigurationValid(configuration))
        {
            throw new EdgeConfigurationException("The configuration is invalid");
        }

        _inputBuffer = inputBuffer;
        _messageStore = messageStore;
        _configuration = configuration;
        _logger = logger;
    }

    public Task<bool> EnqueueAsync(string payload, CancellationToken cancellationToken)
    {
        return EnqueueAsync(payload, ReadOnlyDictionary<string, string>.Empty, cancellationToken);
    }

    public Task<bool> EnqueueAsync(string payload, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);

        ThrowIfFaulted();

        return _inputBuffer.TryAddAsync(payload, headers, cancellationToken);
    }

    public async Task DequeueAsync(uint batchSize, TimeSpan timeOut, Func<ImmutableArray<Message>, Task> process, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfZero(batchSize);

        await _semaphore.WaitAsync(cancellationToken);

        var timeOutSource = new CancellationTokenSource(timeOut);
        var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(timeOutSource.Token, cancellationToken);

        try
        {
            await NonBlockingPeekAsync(batchSize);
            await Task.Run(() => process(_peekedMessages.ToImmutableArray()), linkedSource.Token);

            if (_peekedMessages.Count != 0)
            {
                await NonBlockingAcknowledgeAsync(_currentBatchId);
            }
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task<ImmutableArray<Message>> DequeueAsync(uint batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfZero(batchSize);

        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            await NonBlockingPeekAsync(batchSize);
            await NonBlockingAcknowledgeAsync(_currentBatchId);

            return _peekedMessages.ToImmutableArray();
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task<ImmutableArray<Message>> PeekAsync(uint batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfZero(batchSize);

        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            return await NonBlockingPeekAsync(batchSize);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task AcknowledgeAsync(Guid batchId, CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            await NonBlockingAcknowledgeAsync(batchId);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _isStarted, 1) == 1)
        {
            return;
        }

        var isInitialized = false;

        try
        {
            await _messageStore.InitAsync();
            isInitialized = true;
        }
        catch (Exception exception)
        {
            if (!HandleProcessingFailure(exception, "initializing the store"))
            {
                ThrowIfFaulted();
            }
        }

        StartProcessingLoop(isInitialized, cancellationToken);
    }

    public Task StopAsync()
    {
        Stop();

        return _processingTask;
    }

    public void Dispose()
    {
        Stop();
    }

    private void Stop()
    {
        _stopSource.Cancel();
    }

    private async Task<ImmutableArray<Message>> NonBlockingPeekAsync(uint batchSize)
    {
        _peekedMessages.Clear();
        _currentBatchId = Guid.NewGuid();

        var peekedMessages = await _messageStore.ReadMessagesAsync(batchSize);

        foreach (var message in peekedMessages)
        {
            _peekedMessages.Add(message with { BatchId = _currentBatchId });
        }

        return _peekedMessages.ToImmutableArray();
    }

    private async Task NonBlockingAcknowledgeAsync(Guid batchId)
    {
        if (_peekedMessages.Count == 0)
        {
            return;
        }

        if (!batchId.Equals(_currentBatchId))
        {
            throw new EdgeQueueAcknowledgeException("The batch id is obsolete");
        }

        if (!_peekedMessages.Any(p => p.BatchId.Equals(batchId)))
        {
            throw new EdgeQueueAcknowledgeException("The batch id is invalid");
        }

        var idsToDelete = _peekedMessages.Select(s => s.Id).ToImmutableArray();

        await _messageStore.DeleteMessagesAsync(idsToDelete);

        _messagesOut.AddEvents((uint) idsToDelete.Length);
        _processedMessages += (ulong) idsToDelete.Length;
    }

    private void StartProcessingLoop(bool isInitialized, CancellationToken cancellationToken)
    {
        var loopSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopSource.Token);

        _processingTask = Task.Run(() => ProcessBufferAsync(loopSource, isInitialized));
    }

    private async Task ProcessBufferAsync(CancellationTokenSource loopSource, bool isInitialized)
    {
        using var _ = loopSource;

        var cancellationToken = loopSource.Token;
        var isFirstIteration = true;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (!isFirstIteration)
                {
                    await Task.Delay(_configuration.EdgeProcessingMessagesDelayMs, cancellationToken);
                }

                isFirstIteration = false;

                if (!isInitialized)
                {
                    await _messageStore.InitAsync();
                    isInitialized = true;
                }

                await _semaphore.WaitAsync(cancellationToken);

                try
                {
                    await PersistIncomingMessagesAsync(cancellationToken);
                }
                finally
                {
                    _semaphore.Release();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                if (!HandleProcessingFailure(exception, isInitialized ? "storing incoming messages" : "initializing the store"))
                {
                    break;
                }
            }
        }
    }

    private async Task PersistIncomingMessagesAsync(CancellationToken cancellationToken)
    {
        if (_messageStore.IsFull)
        {
            return;
        }

        var incomingMessages = await _inputBuffer.PeekAllAsync(cancellationToken);

        if (incomingMessages.IsEmpty)
        {
            return;
        }

        var messagesToStore = incomingMessages
            .Select(incomingMessage => new StoreMessage
            {
                Payload = incomingMessage.Payload,
                Headers = incomingMessage.Headers
            })
            .ToImmutableArray();

        var stored = await _messageStore.AddMessagesAsync(messagesToStore);

        if (stored == 0 && _messageStore.ExceedsCapacity(messagesToStore[0]))
        {
            DropMessageThatNeverFits(incomingMessages[0]);

            await _inputBuffer.RemoveAsync(1, CancellationToken.None);

            return;
        }

        if (stored == 0)
        {
            return;
        }

        await _inputBuffer.RemoveAsync(stored, CancellationToken.None);

        _messagesIn.AddEvents((uint) stored);
    }

    private void DropMessageThatNeverFits(BufferMessage message)
    {
        Interlocked.Increment(ref _droppedMessages);

        _logger.LogWarning("Queue {QueueName} dropped a message of {SizeBytes} bytes: it is larger than the whole store (limits: {MaxMessageCount} messages, {MaxMessageSizeBytes} bytes)",
            Name, message.SizeBytes, _messageStore.MaxMessageCount, _messageStore.MaxMessageSizeBytes);
    }

    private bool HandleProcessingFailure(Exception exception, string stage)
    {
        Interlocked.Increment(ref _processingErrors);

        if (_configuration.StoreFailureMode == StoreFailureMode.ThrowException)
        {
            Volatile.Write(ref _fault, exception);

            _logger.LogCritical(exception, "Queue {QueueName} is faulted: {Stage} failed, new messages are rejected", Name, stage);

            return false;
        }

        _logger.LogError(exception, "Queue {QueueName}: {Stage} failed, retrying", Name, stage);

        return true;
    }

    private void ThrowIfFaulted()
    {
        var fault = Volatile.Read(ref _fault);

        if (fault is not null)
        {
            throw new EdgeQueueFaultedException($"The queue {Name} is faulted and does not accept messages", fault);
        }
    }

    public string Name => _configuration.Name;

    public bool IsFaulted => Volatile.Read(ref _fault) is not null;

    public Metrics Metrics => new()
    {
        MessageCount = _messageStore.MessageCount,
        MaxMessageCount = _messageStore.MaxMessageCount,
        MessageSizeBytes = _messageStore.MessageSizeBytes,
        MaxMessageSizeBytes = _messageStore.MaxMessageSizeBytes,
        BufferMessageCount = _inputBuffer.MessageMessageCount,
        MaxBufferMessageCount = _inputBuffer.MaxMessageCount,
        BufferMessageSizeBytes = _inputBuffer.MessageMessagesSize,
        MaxBufferMessageSizeBytes = _inputBuffer.MaxMessageSizeBytes,
        CurrentCurrentId = _messageStore.CurrentId,
        ProcessedMessages = _processedMessages,
        ProcessingErrors = Interlocked.Read(ref _processingErrors),
        DroppedMessages = Interlocked.Read(ref _droppedMessages),
        IsFaulted = IsFaulted,
        CorruptedMessages = _messageStore.CorruptedMessageCount,
        MessagesInPerSecond = _messagesIn.CurrentEventsPerSecond(),
        MessagesOutPerSecond = _messagesOut.CurrentEventsPerSecond()
    };

    public EdgeQueueConfiguration Configuration => _configuration;
}