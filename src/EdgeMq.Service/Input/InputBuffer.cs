using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Exceptions;
using EdgeMq.Service.Model;
using EdgeMq.Service.Support;

namespace EdgeMq.Service.Input;

public sealed class InputBuffer
{
    private readonly InputBufferConfiguration _configuration;
    private readonly Queue<BufferMessage> _messages = new();
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private ulong _currentMessageCount;
    private ulong _currentMessagesSize;

    public InputBuffer(InputBufferConfiguration configuration)
    {
        _configuration = configuration;
    }

    public async Task<bool> TryAddAsync(string payload, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            var payloadSize = (ulong) Encoding.UTF8.GetByteCount(payload);
            var messageSize = MessageSize.GetSizeBytes(payload, headers);

            if (!CheckConstraints(payloadSize, messageSize))
            {
                return false;
            }

            _currentMessagesSize += messageSize;
            _currentMessageCount++;

            var message = new BufferMessage
            {
                Payload = payload,
                Headers = headers,
                SizeBytes = messageSize
            };

            _messages.Enqueue(message);
        }
        finally
        {
            _semaphore.Release();
        }

        return true;
    }

    public async Task<ImmutableArray<BufferMessage>> ReadAllAsync(CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            var messages = _messages.ToImmutableArray();

            RemoveOldest(messages.Length);

            return messages;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task<ImmutableArray<BufferMessage>> PeekAllAsync(CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            return _messages.ToImmutableArray();
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task RemoveAsync(int count, CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken);

        try
        {
            RemoveOldest(count);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    private void RemoveOldest(int count)
    {
        for (var i = 0; i < count && _messages.TryDequeue(out var message); i++)
        {
            _currentMessagesSize -= message.SizeBytes;
            _currentMessageCount--;
        }
    }

    private bool CheckConstraints(ulong payloadSize, ulong messageSize)
    {
        var isFull = _currentMessagesSize + messageSize > _configuration.MaxMessageSizeBytes;
        var isTooBig = payloadSize > _configuration.MaxPayloadSizeBytes;
        var isTooMany = _currentMessageCount + 1 > _configuration.MaxMessageCount;
        var valid = !(isFull || isTooBig || isTooMany);

        if (!valid && _configuration.Mode == ConstraintViolationMode.ThrowException)
        {
            throw new EdgeQueueInputException("Input buffer constraints violated");
        }

        return valid;
    }

    public ulong MessageMessageCount => _currentMessageCount;

    public ulong MessageMessagesSize => _currentMessagesSize;

    public ulong MaxMessageCount => _configuration.MaxMessageCount;

    public ulong MaxMessageSizeBytes => _configuration.MaxMessageSizeBytes;
}