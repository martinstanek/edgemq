using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Store;
using EdgeMq.Service.Store.FileSystem;
using EdgeMq.UnitTests.Support;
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

        addedWhenFull.ShouldBe(0);
        addedAfterDelete.ShouldBe(1);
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
    public async Task AddMessages_IsFull_ReturnsZero()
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

        added.ShouldBe(0);
    }

    [Fact]
    public async Task AddMessages_EmptyList_ReturnsZero()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        var added = await store.AddMessagesAsync([]);

        added.ShouldBe(0);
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
            MaxMessageSizeBytes = 17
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

        added.ShouldBe(3);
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

    [Fact]
    public async Task ReadMessages_FileCutInsideHeader_OtherMessagesStillReadable()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        await context.AddNumberedMessagesAsync(from: 1, count: 3);
        context.OverwriteMessageFile(2, [.."key"u8, 0xFF, .."val"u8]);

        var restartedStore = context.GetMessageStoreOnSamePath();

        await restartedStore.InitAsync();
        var messages = await restartedStore.ReadMessagesAsync();

        messages.Select(m => m.Payload).ShouldBe(["1", "3"]);
    }

    [Fact]
    public async Task ReadMessages_EmptyFileAfterPowerLoss_OtherMessagesStillReadable()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        await context.AddNumberedMessagesAsync(from: 1, count: 3);
        context.OverwriteMessageFile(2, []);

        var restartedStore = context.GetMessageStoreOnSamePath();

        await restartedStore.InitAsync();
        var messages = await restartedStore.ReadMessagesAsync();

        messages.Select(m => m.Payload).ShouldBe(["1", "3"]);
    }

    [Fact]
    public async Task ReadMessages_FileCorruptedAfterStart_SkippedAndBatchFilledFromNextMessages()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        await context.AddNumberedMessagesAsync(from: 1, count: 4);
        context.FlipLastByte(1);
        context.FlipLastByte(2);

        var messages = await store.ReadMessagesAsync(2);

        messages.Select(m => m.Payload).ShouldBe(["3", "4"]);
        store.CorruptedMessageCount.ShouldBe((ulong) 2);
        store.MessageCount.ShouldBe((ulong) 2);
    }

    [Fact]
    public async Task ReadMessages_CorruptedFile_MovedToCorruptedFolder()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        await context.AddNumberedMessagesAsync(from: 1, count: 2);
        context.FlipLastByte(1);

        await store.ReadMessagesAsync();

        context.MessageFileExists(1).ShouldBeFalse();
        context.CorruptedFiles().ShouldHaveSingleItem().ShouldEndWith("-1");
    }

    [Fact]
    public async Task Init_CorruptedFiles_QuarantinedAndNotCounted()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        await context.AddNumberedMessagesAsync(from: 1, count: 3);
        var sizeOfValidMessages = store.MessageSizeBytes / 3 * 2;
        context.OverwriteMessageFile(2, []);

        var restartedStore = context.GetMessageStoreOnSamePath();

        await restartedStore.InitAsync();

        restartedStore.MessageCount.ShouldBe((ulong) 2);
        restartedStore.MessageSizeBytes.ShouldBe(sizeOfValidMessages);
        restartedStore.CorruptedMessageCount.ShouldBe((ulong) 1);
        context.CorruptedFiles().Length.ShouldBe(1);
    }

    [Fact]
    public async Task Init_HighestFileCorrupted_NewMessagesStillStored()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        await context.AddNumberedMessagesAsync(from: 1, count: 3);
        context.OverwriteMessageFile(3, [0x00, 0x00]);

        var restartedStore = context.GetMessageStoreOnSamePath();

        await restartedStore.InitAsync();
        await context.AddNumberedMessagesAsync(from: 4, count: 1);
        var messages = await restartedStore.ReadMessagesAsync();

        messages.Select(m => m.Payload).ShouldBe(["1", "2", "4"]);
    }

    [Fact]
    public async Task Init_FilesFromOlderVersion_TreatedAsCorrupted()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        context.OverwriteMessageFile(1, "old one"u8.ToArray());
        context.OverwriteMessageFile(2, [.."key"u8, 0xFF, .."value"u8, 0xFF, .."old two"u8]);

        var restartedStore = context.GetMessageStoreOnSamePath();

        await restartedStore.InitAsync();
        await context.AddNumberedMessagesAsync(from: 3, count: 1);
        var messages = await restartedStore.ReadMessagesAsync();

        messages.Select(m => m.Payload).ShouldBe(["3"]);
        restartedStore.CorruptedMessageCount.ShouldBe((ulong) 2);
        context.CorruptedFiles().Length.ShouldBe(2);
    }

    [Fact]
    public async Task Init_LeftoverTempFiles_DeletedAndIgnored()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        await context.AddNumberedMessagesAsync(from: 1, count: 1);
        context.WriteFile("2.tmp", [0xFE, 0x45]);

        var restartedStore = context.GetMessageStoreOnSamePath();

        await restartedStore.InitAsync();

        restartedStore.MessageCount.ShouldBe((ulong) 1);
        restartedStore.CorruptedMessageCount.ShouldBe((ulong) 0);
        context.TempFiles().ShouldBeEmpty();
    }

    [Fact]
    public async Task AddMessages_Stored_NoTempFilesLeft()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        await context.AddNumberedMessagesAsync(from: 1, count: 5);

        context.TempFiles().ShouldBeEmpty();
        Enumerable.Range(1, 5).ShouldAllBe(id => context.MessageFileExists((ulong) id));
    }

    [Fact]
    public async Task MessageSizeBytes_AfterRestart_SameAsBeforeRestart()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();

        await store.InitAsync();
        await store.AddMessagesAsync([new StoreMessage { Payload = "payload", Headers = new Dictionary<string, string> { { "key", "value" } } }]);
        var sizeBeforeRestart = store.MessageSizeBytes;

        var restartedStore = context.GetMessageStoreOnSamePath();

        await restartedStore.InitAsync();

        restartedStore.MessageSizeBytes.ShouldBe(sizeBeforeRestart);
    }

    [Fact]
    public async Task ReadMessages_ManyCorruptedFiles_CorruptedFolderCapped()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore();
        var count = FileSystemMessageStore.MaxCorruptedFiles + 5;

        await store.InitAsync();
        await context.AddNumberedMessagesAsync(from: 1, count: count);

        for (var id = 1; id <= count; id++)
        {
            context.OverwriteMessageFile((ulong) id, []);
        }

        var messages = await store.ReadMessagesAsync((uint) count);

        messages.ShouldBeEmpty();
        store.CorruptedMessageCount.ShouldBe((ulong) count);
        context.CorruptedFiles().Length.ShouldBe(FileSystemMessageStore.MaxCorruptedFiles);
    }

    [Theory]
    [InlineData(StoreFailureMode.Ignore)]
    [InlineData(StoreFailureMode.ThrowException)]
    public async Task CorruptedStoredMessage_QueueKeepsWorkingInBothModes(StoreFailureMode mode)
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var path = Path.Combine(Path.GetTempPath(), $"edgemq-corrupted-{Guid.NewGuid():N}");
        var corruptedMessagePath = Path.Combine(path, "2");
        var store = context.GetMessageStore(MessageStoreConfiguration.Default with { Path = path }, setTestPath: false);

        await store.InitAsync();
        await store.AddMessagesAsync([new StoreMessage { Payload = "1" }, new StoreMessage { Payload = "2" }, new StoreMessage { Payload = "3" }]);
        await File.WriteAllBytesAsync(corruptedMessagePath, [.. "key"u8, 0xFF, .. "val"u8]);

        using var queue = context.GetQueue(store, mode);

        await queue.StartAsync(CancellationToken.None);
        var messages = await queue.DequeueAsync(10, CancellationToken.None);
        await queue.EnqueueAsync("4", CancellationToken.None);
        await context.WaitUntilAsync(() => queue.Metrics.MessageCount == 1);

        messages.Select(m => m.Payload).ShouldBe(["1", "3"]);
        queue.IsFaulted.ShouldBeFalse();
        queue.Metrics.CorruptedMessages.ShouldBe((ulong)1);
    }

    [Fact]
    public async Task AddMessages_BatchExceedsCountQuota_OnlyWhatFitsStored()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore(new MessageStoreConfiguration { MaxMessageCount = 3 });

        await store.InitAsync();
        await context.AddNumberedMessagesAsync(from: 1, count: 5);
        var messages = await store.ReadMessagesAsync(10);

        messages.Select(m => m.Payload).ShouldBe(["1", "2", "3"]);
        context.MessageFileExists(4).ShouldBeFalse();
    }

    [Fact]
    public async Task AddMessages_BatchExceedsSizeQuota_OnlyWhatFitsStored()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore(new MessageStoreConfiguration { MaxMessageSizeBytes = 10 });

        await store.InitAsync();
        await store.AddMessagesAsync([new StoreMessage { Payload = "aaaa" }, new StoreMessage { Payload = "bbbb" }, new StoreMessage { Payload = "cccc" }]);

        store.MessageCount.ShouldBe((ulong) 2);
        store.MessageSizeBytes.ShouldBe((ulong) 8);
        context.MessageFileExists(3).ShouldBeFalse();
    }

    [Fact]
    public async Task AddMessages_MessageDoesNotFit_LaterSmallerMessagesNotStoredAhead()
    {
        using var context = new FileSystemMessageStoreTestsContext();
        var store = context.GetMessageStore(new MessageStoreConfiguration { MaxMessageSizeBytes = 12 });

        await store.InitAsync();
        await store.AddMessagesAsync([new StoreMessage { Payload = "aaaa" }, new StoreMessage { Payload = "bbbbbbbbbb" }, new StoreMessage { Payload = "c" }]);
        var messages = await store.ReadMessagesAsync(10);

        messages.Select(m => m.Payload).ShouldBe(["aaaa"]);
    }


    private sealed class FileSystemMessageStoreTestsContext : QueueTestContext, IDisposable
    {
        private MessageStoreConfiguration _config = MessageStoreConfiguration.Default;
        private string _path = string.Empty;
        private IMessageStore? _store;

        public IMessageStore GetMessageStore()
        {
            return GetMessageStore(MessageStoreConfiguration.Default);
        }

        public IMessageStore GetMessageStore(MessageStoreConfiguration configuration, bool setTestPath = true)
        {

            _config = setTestPath
                ? configuration with
                {
                    Path = "./test-queue"
                }
                : configuration;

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

        public void OverwriteMessageFile(ulong id, byte[] content)
        {
            File.WriteAllBytes(Path.Combine(_path, id.ToString()), content);
        }

        public void FlipLastByte(ulong id)
        {
            var path = Path.Combine(_path, id.ToString());
            var bytes = File.ReadAllBytes(path);

            bytes[^1] ^= 0x01;

            File.WriteAllBytes(path, bytes);
        }

        public void WriteFile(string name, byte[] content)
        {
            File.WriteAllBytes(Path.Combine(_path, name), content);
        }

        public string[] CorruptedFiles()
        {
            var folder = Path.Combine(_path, FileSystemMessageStore.CorruptedFolderName);

            return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
        }

        public string[] TempFiles()
        {
            return Directory.GetFiles(_path, "*" + FileSystemMessageStore.TempFileExtension);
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
