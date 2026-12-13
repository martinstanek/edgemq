using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Model;
using EdgeMq.Service.Store;
using EdgeMq.Service.Store.InMemory;

namespace EdgeMq.UnitTests.Service.Store;

internal sealed class FlakyMessageStore : IMessageStore
{
    private readonly InMemoryMessageStore _inner = new(new MessageStoreConfiguration());
    private int _initAttempts;
    private int _addAttempts;

    public Func<int, bool> FailInit { get; init; } = _ => false;

    public Func<int, bool> FailAdd { get; init; } = _ => false;

    public Func<int, bool> RejectAdd { get; init; } = _ => false;

    public int InitAttempts => Volatile.Read(ref _initAttempts);

    public int AddAttempts => Volatile.Read(ref _addAttempts);

    public Task InitAsync()
    {
        var attempt = Interlocked.Increment(ref _initAttempts);

        return FailInit(attempt)
            ? throw new InvalidOperationException("Simulated init failure")
            : _inner.InitAsync();
    }

    public Task<int> AddMessagesAsync(ImmutableArray<StoreMessage> messages)
    {
        var attempt = Interlocked.Increment(ref _addAttempts);

        if (FailAdd(attempt))
        {
            throw new InvalidOperationException("Simulated add failure");
        }

        return RejectAdd(attempt)
            ? Task.FromResult(0)
            : _inner.AddMessagesAsync(messages);
    }

    public Task<ImmutableArray<Message>> ReadMessagesAsync() => _inner.ReadMessagesAsync();

    public Task<ImmutableArray<Message>> ReadMessagesAsync(uint batchSize) => _inner.ReadMessagesAsync(batchSize);

    public Task DeleteMessagesAsync(ImmutableArray<ulong> messageIds) => _inner.DeleteMessagesAsync(messageIds);

    public bool ExceedsCapacity(StoreMessage message) => _inner.ExceedsCapacity(message);

    public bool IsFull => _inner.IsFull;

    public ulong MessageCount => _inner.MessageCount;

    public ulong MessageSizeBytes => _inner.MessageSizeBytes;

    public ulong MaxMessageCount => _inner.MaxMessageCount;

    public ulong MaxMessageSizeBytes => _inner.MaxMessageSizeBytes;

    public ulong CurrentId => _inner.CurrentId;

    public ulong CorruptedMessageCount => _inner.CorruptedMessageCount;
}