using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Service;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Exceptions;
using Shouldly;
using Xunit;

namespace EdgeMq.UnitTests.Service;

public sealed class QueueManagerTests
{
    [Theory]
    [InlineData("aa#bbb")]
    [InlineData("čřť")]
    [InlineData("_aaa_")]
    public void AddQueue_NameIsInvalid_Throws(string queueName)
    {
        var manager = new QueueManager();
        var config = EdgeQueueConfiguration.Default with { Name = queueName };

        Should.Throw<EdgeQueueException>(() => manager.AddQueue(config));
    }

    [Fact]
    public void AddQueue_NameHasMaximumLength_Adds()
    {
        var manager = new QueueManager();
        var name = new string('a', 64);

        manager.AddQueue(EdgeQueueConfiguration.Default with { Name = name });

        manager[name].Name.ShouldBe(name);
    }

    [Fact]
    public void AddQueue_NameIsAlreadyAdded_Ignores()
    {
        var manager = new QueueManager();

        manager.AddQueue(EdgeQueueConfiguration.Default with { Name = "test1"});
        manager.AddQueue(EdgeQueueConfiguration.Default with { Name = "test2"});
        manager.AddQueue(EdgeQueueConfiguration.Default with { Name = "test2"});

        manager.QueueNames.Length.ShouldBe(2);
        manager["test1"].Name.ShouldBe("test1");
        manager["test2"].Name.ShouldBe("test2");
    }

    [Fact]
    public async Task StartAsync_StrictMode_StorePathUnusable_ThrowsAndQueueFaulted()
    {
        using var blockedPath = new BlockedStorePath();
        var manager = new QueueManager();

        manager.AddQueue(blockedPath.GetConfiguration("strict", StoreFailureMode.ThrowException));

        await Should.ThrowAsync<EdgeQueueFaultedException>(() => manager.StartAsync(CancellationToken.None));

        manager["strict"].IsFaulted.ShouldBeTrue();
        await manager.StopAsync();
    }

    [Fact]
    public async Task StartAsync_IgnoreMode_StorePathUnusable_StartsAndKeepsRetrying()
    {
        using var blockedPath = new BlockedStorePath();
        var manager = new QueueManager();

        manager.AddQueue(blockedPath.GetConfiguration("lenient", StoreFailureMode.Ignore));

        await manager.StartAsync(CancellationToken.None);

        manager["lenient"].IsFaulted.ShouldBeFalse();
        manager["lenient"].Metrics.ProcessingErrors.ShouldBeGreaterThanOrEqualTo((ulong) 1);
        await manager.StopAsync();
    }

    [Fact]
    public async Task StartAsync_IgnoreMode_StorePathBecomesUsable_QueueRecovers()
    {
        using var blockedPath = new BlockedStorePath();
        var manager = new QueueManager();

        manager.AddQueue(blockedPath.GetConfiguration("lenient", StoreFailureMode.Ignore));

        await manager.StartAsync(CancellationToken.None);
        await manager["lenient"].EnqueueAsync("test", CancellationToken.None);
        blockedPath.Unblock();

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);

        while (manager["lenient"].Metrics.MessageCount == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        manager["lenient"].Metrics.MessageCount.ShouldBe((ulong) 1);
        await manager.StopAsync();
    }

    private sealed class BlockedStorePath : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), "edgemq-tests", Guid.NewGuid().ToString("N"));

        public BlockedStorePath()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, "not a directory");
        }

        public EdgeQueueConfiguration GetConfiguration(string name, StoreFailureMode mode)
        {
            return EdgeQueueConfiguration.Default with
            {
                Name = name,
                IsInMemory = false,
                StoreFailureMode = mode,
                StoreConfiguration = new MessageStoreConfiguration { Path = _path }
            };
        }

        public void Unblock()
        {
            File.Delete(_path);
        }

        public void Dispose()
        {
            if (File.Exists(_path))
            {
                File.Delete(_path);
            }

            if (Directory.Exists(_path))
            {
                Directory.Delete(_path, recursive: true);
            }
        }
    }
}