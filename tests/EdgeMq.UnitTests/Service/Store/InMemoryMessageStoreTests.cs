using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Store;
using EdgeMq.Service.Store.InMemory;
using Shouldly;
using Xunit;

namespace EdgeMq.UnitTests.Service.Store;

public sealed class InMemoryMessageStoreTests
{
    [Fact]
    public async Task AddMessages_MessagesAdded()
    {
        var config = new MessageStoreConfiguration();
        var store = new InMemoryMessageStore(config);
        var message = new StoreMessage { Payload = "hello" };

        await store.AddMessagesAsync([message, message]);

        store.MessageCount.ShouldBe((ulong) 2);
        store.MessageSizeBytes.ShouldBe((ulong) 10);
    }

    [Fact]
    public async Task AddMessages_EmptyList_ReturnsZero()
    {
        var config = new MessageStoreConfiguration();
        var store = new InMemoryMessageStore(config);

        var added = await store.AddMessagesAsync([]);

        added.ShouldBe(0);
    }

    [Fact]
    public async Task AddMessages_IsFull_ReturnsZero()
    {
        var config = new MessageStoreConfiguration
        {
            MaxMessageCount = 2
        };
        var store = new InMemoryMessageStore(config);
        var message = new StoreMessage { Payload = "hello" };

        await store.AddMessagesAsync([message, message, message]);
        var added = await store.AddMessagesAsync([message]);

        added.ShouldBe(0);
    }

    [Fact]
    public async Task DeleteMessages_MessagesDeleted()
    {
        var config = new MessageStoreConfiguration();
        var store = new InMemoryMessageStore(config);
        var message = new StoreMessage { Payload = "hello" };

        await store.AddMessagesAsync([message, message]);

        var messages = await store.ReadMessagesAsync();

        messages.Length.ShouldBe(2);

        await store.DeleteMessagesAsync([messages.First().Id]);

        store.MessageCount.ShouldBe((ulong) 1);
        store.MessageSizeBytes.ShouldBe((ulong) 5);

        await store.DeleteMessagesAsync([messages.Last().Id]);

        store.MessageCount.ShouldBe((ulong) 0);
        store.MessageSizeBytes.ShouldBe((ulong) 0);
    }

    [Fact]
    public async Task IsFull_CountExceeded_ReturnsTrue()
    {
        var config = new MessageStoreConfiguration
        {
            MaxMessageCount = 4
        };
        var store = new InMemoryMessageStore(config);
        var message = new StoreMessage { Payload = "hello" };

        await store.AddMessagesAsync([message, message, message, message]);

        store.IsFull.ShouldBeTrue();
    }

    [Fact]
    public async Task IsFull_CountNotExceeded_ReturnsFalse()
    {
        var config = new MessageStoreConfiguration
        {
            MaxMessageCount = 4
        };
        var store = new InMemoryMessageStore(config);
        var message = new StoreMessage { Payload = "hello" };

        await store.AddMessagesAsync([message, message, message]);

        store.IsFull.ShouldBeFalse();
    }

    [Fact]
    public async Task IsFull_SizeExceeded_ReturnsTrue()
    {
        var config = new MessageStoreConfiguration
        {
            MaxMessageSizeBytes = 15
        };
        var store = new InMemoryMessageStore(config);
        var message = new StoreMessage { Payload = "hello" };

        await store.AddMessagesAsync([message, message, message]);

        store.IsFull.ShouldBeTrue();
    }

    [Fact]
    public async Task IsFull_HeadersAccounted_SizeExceeded_ReturnsTrue()
    {
        var config = new MessageStoreConfiguration
        {
            MaxMessageSizeBytes = 15
        };
        var store = new InMemoryMessageStore(config);
        var message = new StoreMessage
        {
            Payload = "hello",
            Headers = new Dictionary<string, string> {{"hello", "hello"}}
        };

        await store.AddMessagesAsync([message]);

        store.IsFull.ShouldBeTrue();
    }

    [Fact]
    public async Task IsFull_SizeNotExceeded_ReturnsFalse()
    {
        var config = new MessageStoreConfiguration
        {
            MaxMessageSizeBytes = 100
        };
        var store = new InMemoryMessageStore(config);
        var message = new StoreMessage { Payload = "hello" };

        await store.AddMessagesAsync([message, message, message]);

        store.IsFull.ShouldBeFalse();
    }

    [Fact]
    public async Task ReadMessages_AfterDeletesAndMoreAdds_ReturnedInFifoOrder()
    {
        var store = new InMemoryMessageStore(new MessageStoreConfiguration());

        await store.InitAsync();
        await store.AddMessagesAsync(NumberedMessages(from: 0, count: 100));

        var oldest = await store.ReadMessagesAsync(batchSize: 90);
        await store.DeleteMessagesAsync(oldest.Select(m => m.Id).ToImmutableArray());
        await store.AddMessagesAsync(NumberedMessages(from: 100, count: 100));

        var messages = await store.ReadMessagesAsync(batchSize: 20);

        messages.Select(m => m.Payload).ShouldBe(Enumerable.Range(90, 20).Select(i => i.ToString()));
        messages.Select(m => m.Id).ShouldBeInOrder(SortDirection.Ascending);
        store.MessageCount.ShouldBe((ulong) 110);
    }

    [Fact]
    public async Task ReadMessages_BatchIsZero_EmptyArrayReturned()
    {
        var config = new MessageStoreConfiguration();
        var store = new InMemoryMessageStore(config);

        await store.InitAsync();

        var messages = await store.ReadMessagesAsync(batchSize: 0);

        messages.ShouldBeEmpty();
    }

    private static ImmutableArray<StoreMessage> NumberedMessages(int from, int count)
    {
        return Enumerable.Range(from, count)
            .Select(i => new StoreMessage { Payload = i.ToString() })
            .ToImmutableArray();
    }

    [Fact]
    public async Task AddMessages_BatchExceedsCountQuota_OnlyWhatFitsStored()
    {
        var store = new InMemoryMessageStore(new MessageStoreConfiguration { MaxMessageCount = 3 });

        await store.AddMessagesAsync([..Payloads("1", "2", "3", "4", "5")]);
        var messages = await store.ReadMessagesAsync(10);

        messages.Select(m => m.Payload).ShouldBe(["1", "2", "3"]);
    }

    [Fact]
    public async Task AddMessages_BatchExceedsSizeQuota_OnlyWhatFitsStored()
    {
        var store = new InMemoryMessageStore(new MessageStoreConfiguration { MaxMessageSizeBytes = 10 });

        await store.AddMessagesAsync([..Payloads("aaaa", "bbbb", "cccc")]);

        store.MessageCount.ShouldBe((ulong) 2);
        store.MessageSizeBytes.ShouldBe((ulong) 8);
    }

    [Fact]
    public async Task AddMessages_MessageDoesNotFit_LaterSmallerMessagesNotStoredAhead()
    {
        var store = new InMemoryMessageStore(new MessageStoreConfiguration { MaxMessageSizeBytes = 12 });

        await store.AddMessagesAsync([..Payloads("aaaa", "bbbbbbbbbb", "c")]);
        var messages = await store.ReadMessagesAsync(10);

        messages.Select(m => m.Payload).ShouldBe(["aaaa"]);
    }

    private static IEnumerable<StoreMessage> Payloads(params string[] payloads)
    {
        return payloads.Select(payload => new StoreMessage { Payload = payload });
    }

}
