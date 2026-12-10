using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Store;
using EdgeMq.Service.Store.FileSystem;
using Shouldly;
using Xunit;

namespace EdgeMq.UnitTests.Service.Store;

public sealed class FileSystemMessageStoreTests
{
    [Fact]
    public async Task Init_DirectoryIsEmpty_ValuesAreZero()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();

        store.MessageCount.ShouldBe((ulong) 0);
        store.CurrentId.ShouldBe((ulong) 0);
        store.MessageSizeBytes.ShouldBe((ulong) 0);
    }

    [Fact]
    public async Task Init_DirectoryIsNotEmpty_ValuesAreNotZero()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();
        var message = new StoreMessage { Payload = "test" };

        await store.InitAsync();
        await store.AddMessagesAsync([message]);
        await store.InitAsync();

        store.MessageCount.ShouldBe((ulong) 1);
        store.CurrentId.ShouldBe((ulong) 1);
        store.MessageSizeBytes.ShouldBe((ulong) 4);
    }

    [Fact]
    public async Task Init_NewStoreOnExistingDirectory_MessagesReloaded()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        await store.AddMessagesAsync([
            new StoreMessage { Payload = "one" },
            new StoreMessage { Payload = "two" },
            new StoreMessage { Payload = "six" }]);

        var restartedStore = context.GetMessageStoreOnSamePath();

        await restartedStore.InitAsync();
        var messages = await restartedStore.ReadMessagesAsync();

        restartedStore.MessageCount.ShouldBe((ulong) 3);
        restartedStore.CurrentId.ShouldBe((ulong) 3);
        restartedStore.MessageSizeBytes.ShouldBe((ulong) 9);
        messages.Select(m => m.Payload).ShouldBe(["one", "two", "six"], ignoreOrder: true);
    }

    [Fact]
    public async Task Init_NewStoreOnExistingDirectory_NewMessagesDoNotOverwriteExisting()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        await store.AddMessagesAsync([new StoreMessage { Payload = "old" }]);

        var restartedStore = context.GetMessageStoreOnSamePath();

        await restartedStore.InitAsync();
        await restartedStore.AddMessagesAsync([new StoreMessage { Payload = "new" }]);
        var messages = await restartedStore.ReadMessagesAsync();

        restartedStore.MessageCount.ShouldBe((ulong) 2);
        restartedStore.CurrentId.ShouldBe((ulong) 2);
        messages.Select(m => m.Payload).ShouldBe(["old", "new"], ignoreOrder: true);
    }

    [Fact]
    public async Task Init_CalledTwice_ValuesAreNotDoubled()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        await store.AddMessagesAsync([new StoreMessage { Payload = "test" }]);
        await store.InitAsync();
        await store.InitAsync();

        store.MessageCount.ShouldBe((ulong) 1);
        store.CurrentId.ShouldBe((ulong) 1);
        store.MessageSizeBytes.ShouldBe((ulong) 4);
    }

    [Fact]
    public async Task AddMessages_IsFull_StoreRemainsUsable()
    {
        var config = new MessageStoreConfiguration
        {
            MaxMessageCount = 2
        };
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore(config);
        var message = new StoreMessage { Payload = "test" };
        var timeOut = TimeSpan.FromSeconds(5);

        await store.InitAsync();
        await store.AddMessagesAsync([message, message, message]);
        var addedWhenFull = await store.AddMessagesAsync([message]).WaitAsync(timeOut);

        var messages = await store.ReadMessagesAsync().WaitAsync(timeOut);
        await store.DeleteMessagesAsync(messages.Select(m => m.Id).ToImmutableArray()).WaitAsync(timeOut);
        var addedAfterDelete = await store.AddMessagesAsync([message]).WaitAsync(timeOut);

        addedWhenFull.ShouldBeFalse();
        addedAfterDelete.ShouldBeTrue();
        store.MessageCount.ShouldBe((ulong) 1);
    }

    [Fact]
    public async Task AddMessages_InputIsValid_MessagesPersisted()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();
        var message = new StoreMessage { Payload = "test" };

        await store.InitAsync();
        await store.AddMessagesAsync([message, message, message]);

        store.MessageCount.ShouldBe((ulong) 3);
        store.CurrentId.ShouldBe((ulong) 3);
        store.MessageSizeBytes.ShouldBe((ulong) 12);
    }

    [Fact]
    public async Task AddMessages_IsFull_ReturnsFalse()
    {
        var config = new MessageStoreConfiguration
        {
            MaxMessageCount = 2
        };
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore(config);
        var message = new StoreMessage { Payload = "test" };

        await store.InitAsync();
        await store.AddMessagesAsync([message, message, message]);
        var added = await store.AddMessagesAsync([message, message, message]);

        added.ShouldBeFalse();
    }

    [Fact]
    public async Task AddMessages_EmptyList_ReturnsFalse()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        var added = await store.AddMessagesAsync([]);

        added.ShouldBeFalse();
    }

    [Fact]
    public async Task ReadMessages_InputIsValid_MessagesReturned()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();
        var message = new StoreMessage { Payload = "test" };

        await store.InitAsync();
        await store.AddMessagesAsync([message, message, message]);

        var messages = await store.ReadMessagesAsync();

        messages.Length.ShouldBe(3);
    }

    [Fact]
    public async Task ReadMessages_BatchIsZero_EmptyArrayReturned()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();

        var messages = await store.ReadMessagesAsync(batchSize: 0);

        messages.ShouldBeEmpty();
    }

    [Fact]
    public async Task DeleteMessages_InputIsValid_MessagesDeleted()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();
        var message = new StoreMessage { Payload = "test" };

        await store.InitAsync();
        await store.AddMessagesAsync([message, message, message]);

        var messages = await store.ReadMessagesAsync();
        var ids = messages.Select(s => s.Id).ToImmutableArray();

        await store.DeleteMessagesAsync(ids);

        store.MessageCount.ShouldBe((ulong) 0);
        store.CurrentId.ShouldBe((ulong) 0);
        store.MessageSizeBytes.ShouldBe((ulong) 0);
    }

    [Fact]
    public async Task DeleteMessages_SomeIdsProvided_MessagesDeleted()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();
        var message = new StoreMessage { Payload = "test" };

        await store.InitAsync();
        await store.AddMessagesAsync([message, message, message]);

        var messages = await store.ReadMessagesAsync(2);
        var ids = messages.Select(s => s.Id).ToImmutableArray();

        await store.DeleteMessagesAsync(ids);

        messages.Length.ShouldBe(2);
        store.MessageCount.ShouldBe((ulong) 1);
        store.CurrentId.ShouldBe((ulong) 3);
        store.MessageSizeBytes.ShouldBe((ulong) 4);
    }

    [Fact]
    public async Task IsFull_CountExceeded_ReturnsTrue()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var config = new MessageStoreConfiguration
        {
            MaxMessageCount = 4
        };
        var store = context.GetMessageStore(config);
        var message = new StoreMessage { Payload = "test" };

        await store.InitAsync();
        await store.AddMessagesAsync([message, message, message, message]);

        store.IsFull.ShouldBeTrue();
    }

    [Fact]
    public async Task IsFull_CountNotExceeded_ReturnsFalse()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var config = new MessageStoreConfiguration
        {
            MaxMessageCount = 4
        };
        var store = context.GetMessageStore(config);
        var message = new StoreMessage { Payload = "test" };

        await store.InitAsync();
        await store.AddMessagesAsync([message, message, message]);

        store.IsFull.ShouldBeFalse();
    }

    [Fact]
    public async Task IsFull_SizeExceeded_ReturnsTrue()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var config = new MessageStoreConfiguration
        {
            MaxMessageSizeBytes = 15
        };
        var store = context.GetMessageStore(config);
        var message = new StoreMessage { Payload = "hello" };

        await store.InitAsync();
        await store.AddMessagesAsync([message, message, message]);

        store.IsFull.ShouldBeTrue();
    }

    [Fact]
    public async Task IsFull_HeadersAccounted_SizeExceeded_ReturnsTrue()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var config = new MessageStoreConfiguration
        {
            MaxMessageSizeBytes = 15
        };
        var store = context.GetMessageStore(config);

        var message = new StoreMessage
        {
            Payload = "hello",
            Headers = new Dictionary<string, string> {{"hello", "hello"}}
        };

        await store.InitAsync();
        await store.AddMessagesAsync([message]);

        store.IsFull.ShouldBeTrue();
    }

    [Fact]
    public async Task IsFull_SizeNotExceeded_ReturnsFalse()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var config = new MessageStoreConfiguration
        {
            MaxMessageSizeBytes = 100
        };
        var store = context.GetMessageStore(config);
        var message = new StoreMessage { Payload = "test" };

        await store.InitAsync();
        await store.AddMessagesAsync([message, message, message]);

        store.IsFull.ShouldBeFalse();
    }

    [Fact]
    public async Task ReadMessages_AfterDeletesAndMoreAdds_ReturnedInFifoOrder()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        await context.AddNumberedMessagesAsync(from: 0, count: 100);
        await context.DeleteOldestAsync(count: 90);
        await context.AddNumberedMessagesAsync(from: 100, count: 100);

        var messages = await store.ReadMessagesAsync(batchSize: 20);

        messages.Select(m => m.Payload).ShouldBe(context.NumberedPayloads(from: 90, count: 20));
        messages.Select(m => m.Id).ShouldBeInOrder(SortDirection.Ascending);
    }

    [Fact]
    public async Task ReadMessages_AfterRestart_ReturnedInFifoOrder()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        await context.AddNumberedMessagesAsync(from: 0, count: 100);
        await context.DeleteOldestAsync(count: 90);
        await context.AddNumberedMessagesAsync(from: 100, count: 100);

        var restartedStore = context.GetMessageStoreOnSamePath();

        await restartedStore.InitAsync();
        var messages = await restartedStore.ReadMessagesAsync(batchSize: 20);

        messages.Select(m => m.Payload).ShouldBe(context.NumberedPayloads(from: 90, count: 20));
        messages.Select(m => m.Id).ShouldBeInOrder(SortDirection.Ascending);
    }

    [Fact]
    public async Task AddMessages_WriteFailsMidBatch_BatchRolledBack()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        context.BlockMessageId(2);

        var exception = await context.RecordExceptionAsync(() => store.AddMessagesAsync([
            new StoreMessage { Payload = "a" },
            new StoreMessage { Payload = "b" },
            new StoreMessage { Payload = "c" }]));

        exception.ShouldNotBeNull();
        store.MessageCount.ShouldBe((ulong) 0);
        store.MessageSizeBytes.ShouldBe((ulong) 0);
        store.CurrentId.ShouldBe((ulong) 0);
        context.MessageFileExists(1).ShouldBeFalse();
        (await store.ReadMessagesAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task AddMessages_RetryAfterRolledBackBatch_StoredOnceInOrder()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();
        ImmutableArray<StoreMessage> batch = [
            new StoreMessage { Payload = "a" },
            new StoreMessage { Payload = "b" },
            new StoreMessage { Payload = "c" }];

        await store.InitAsync();
        context.BlockMessageId(2);
        await context.RecordExceptionAsync(() => store.AddMessagesAsync(batch));
        context.UnblockMessageId(2);

        var added = await store.AddMessagesAsync(batch);
        var messages = await store.ReadMessagesAsync();

        added.ShouldBeTrue();
        messages.Select(m => m.Payload).ShouldBe(["a", "b", "c"]);
        messages.Select(m => m.Id).ShouldBe([1UL, 2UL, 3UL]);
        store.MessageCount.ShouldBe((ulong) 3);
    }

    [Fact]
    public async Task AddMessages_WriteFailsInLaterBatch_EarlierBatchesKept()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        await store.AddMessagesAsync([new StoreMessage { Payload = "kept" }]);
        context.BlockMessageId(3);

        var exception = await context.RecordExceptionAsync(() => store.AddMessagesAsync([
            new StoreMessage { Payload = "x" },
            new StoreMessage { Payload = "y" }]));

        var messages = await store.ReadMessagesAsync();

        exception.ShouldNotBeNull();
        messages.Select(m => m.Payload).ShouldBe(["kept"]);
        store.MessageCount.ShouldBe((ulong) 1);
        store.CurrentId.ShouldBe((ulong) 1);
        context.MessageFileExists(2).ShouldBeFalse();
    }

    private sealed class FileSystemMessageStoreTestsContext : IDisposable
    {
        private MessageStoreConfiguration _config = MessageStoreConfiguration.Default;
        private string _path = string.Empty;
        private IMessageStore? _store;

        public IMessageStore GetMessageStore()
        {
            return GetMessageStore(MessageStoreConfiguration.Default);
        }

        public IMessageStore GetMessageStore(MessageStoreConfiguration configuration)
        {
            _config = configuration with
            {
                Path = "./test-queue"
            };

            _path = _config.Path;
            _store = new FileSystemMessageStore(_config);

            return _store;
        }

        public IMessageStore GetMessageStoreOnSamePath()
        {
            _store = new FileSystemMessageStore(_config);

            return _store;
        }

        public void Dispose()
        {
            if (Directory.Exists(_path))
            {
                Directory.Delete(_path, recursive: true);
            }
        }

        public Task AddNumberedMessagesAsync(int from, int count)
        {
            if (_store is null)
            {
                throw new InvalidOperationException();
            }

            var messages = NumberedPayloads(from, count)
                .Select(payload => new StoreMessage { Payload = payload })
                .ToImmutableArray();

            return _store.AddMessagesAsync(messages);
        }

        public async Task DeleteOldestAsync(uint count)
        {
            if (_store is null)
            {
                throw new InvalidOperationException();
            }

            var oldest = await _store.ReadMessagesAsync(count);

            await _store.DeleteMessagesAsync(oldest.Select(m => m.Id).ToImmutableArray());
        }

        public string[] NumberedPayloads(int from, int count)
        {
            return Enumerable.Range(from, count).Select(i => i.ToString()).ToArray();
        }

        public void BlockMessageId(ulong id)
        {
            Directory.CreateDirectory(Path.Combine(_path, id.ToString()));
        }

        public void UnblockMessageId(ulong id)
        {
            Directory.Delete(Path.Combine(_path, id.ToString()));
        }

        public bool MessageFileExists(ulong id)
        {
            return File.Exists(Path.Combine(_path, id.ToString()));
        }

        public async Task<Exception?> RecordExceptionAsync(Func<Task> action)
        {
            try
            {
                await action();

                return null;
            }
            catch (Exception exception)
            {
                return exception;
            }
        }
    }
}