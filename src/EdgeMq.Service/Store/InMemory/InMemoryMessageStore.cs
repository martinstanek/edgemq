using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.Immutable;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Model;

namespace EdgeMq.Service.Store.InMemory;

public sealed class InMemoryMessageStore : IMessageStore
{
    private readonly SortedDictionary<ulong, Message> _messages = new();
    private readonly MessageStoreConfiguration _configuration;
    private readonly Lock _lock = new();
    private ulong _currentCount;
    private ulong _currentSize;
    private ulong _currentId;

    public InMemoryMessageStore(MessageStoreConfiguration configuration)
    {
        _configuration = configuration;
    }

    public Task InitAsync()
    {
        lock (_lock)
        {
            _currentCount = 0;
            _currentSize = 0;
            _currentId = 0;
        }

        return Task.CompletedTask;
    }

    public Task<int> AddMessagesAsync(ImmutableArray<StoreMessage> messages)
    {
        var stored = 0;

        lock (_lock)
        {
            foreach (var m in messages)
            {
                var size = m.GetMessageSizeBytes();

                if (!Fits(size))
                {
                    break;
                }

                var message = new Message
                {
                    Id = GetNextId(),
                    Payload = m.Payload,
                    Headers = m.Headers
                };

                _messages[message.Id] = message;
                _currentCount++;
                _currentSize += size;
                stored++;
            }
        }

        return Task.FromResult(stored);
    }

    public bool ExceedsCapacity(StoreMessage message)
    {
        return message.GetMessageSizeBytes() > _configuration.MaxMessageSizeBytes;
    }

    private bool Fits(ulong size)
    {
        return _currentCount < _configuration.MaxMessageCount && _currentSize + size <= _configuration.MaxMessageSizeBytes;
    }

    public Task<ImmutableArray<Message>> ReadMessagesAsync()
    {
        return ReadMessagesAsync(_configuration.DefaultBatchSize);
    }

    public Task<ImmutableArray<Message>> ReadMessagesAsync(uint batchSize)
    {
        if (batchSize == 0)
        {
            return Task.FromResult(ImmutableArray<Message>.Empty);
        }

        lock (_lock)
        {
            var result = _messages.Values
                .Take((int) batchSize)
                .ToImmutableArray();

            return Task.FromResult(result);
        }
    }

    public Task DeleteMessagesAsync(ImmutableArray<ulong> messageIds)
    {
        lock (_lock)
        {
            foreach (var messageId in messageIds)
            {
                if (!_messages.Remove(messageId, out var deletedMessage))
                {
                    continue;
                }

                _currentCount--;
                _currentSize -= deletedMessage.GetMessageSizeBytes();
            }
        }

        return Task.CompletedTask;
    }

    private ulong GetNextId()
    {
        return Interlocked.Increment(ref _currentId);
    }

    public bool IsFull => _currentCount >= _configuration.MaxMessageCount || _currentSize >= _configuration.MaxMessageSizeBytes;

    public ulong MessageCount => _currentCount;

    public ulong MessageSizeBytes => _currentSize;

    public ulong CurrentId => _currentId;

    public ulong CorruptedMessageCount => 0;

    public ulong MaxMessageCount => _configuration.MaxMessageCount;

    public ulong MaxMessageSizeBytes => _configuration.MaxMessageSizeBytes;
}