using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Exceptions;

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
            if (!CheckConstraints(payload))
            {
                return false;
            }

            _currentMessagesSize += (uint) payload.Length;
            _currentMessageCount++;

            var message = new BufferMessage
            {
                Payload = payload,
                Headers = headers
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
            _currentMessagesSize -= (uint) message.Payload.Length;
            _currentMessageCount--;
        }
    }

    private bool CheckConstraints(string payload)
    {
        var payloadBytesCount = (uint) Encoding.UTF8.GetByteCount(payload);
        var isFull = _currentMessagesSize + payloadBytesCount > _configuration.MaxMessageSizeBytes;
        var isTooBig = payloadBytesCount > (int) _configuration.MaxPayloadSizeBytes;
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

    public ulong MaxMessageSizeBytes => _configuration.MaxPayloadSizeBytes;
}