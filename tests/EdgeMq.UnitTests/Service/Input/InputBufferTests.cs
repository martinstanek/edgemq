using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Exceptions;
using EdgeMq.Service.Input;
using Shouldly;
using Xunit;

namespace EdgeMq.UnitTests.Service.Input;

public sealed class InputBufferTests
{
    [Fact]
    public async Task Add_MessagesAdded()
    {
        var config = new InputBufferConfiguration();
        var buffer = new InputBuffer(config);
        var token = CancellationToken.None;
        var headers = ReadOnlyDictionary<string, string>.Empty;
        var message = "hello";

        await buffer.TryAddAsync(message, headers, token);
        await buffer.TryAddAsync(message, headers, token);
        await buffer.TryAddAsync(message, headers, token);

        buffer.MessageMessageCount.ShouldBe((ulong) 3);
        buffer.MessageMessagesSize.ShouldBe((ulong) 15);

        var messages = await buffer.ReadAllAsync(token);

        messages.Length.ShouldBe(3);
        buffer.MessageMessageCount.ShouldBe((ulong) 0);
        buffer.MessageMessagesSize.ShouldBe((ulong) 0);
    }

    [Fact]
    public async Task ReadAllAsync_NoMessages_ReturnsEmptyList()
    {
        var config = new InputBufferConfiguration();
        var buffer = new InputBuffer(config);
        var token = CancellationToken.None;
        var headers = ReadOnlyDictionary<string, string>.Empty;
        var message = "hello";

        await buffer.TryAddAsync(message, headers, token);
        await buffer.TryAddAsync(message, headers, token);
        await buffer.TryAddAsync(message, headers, token);

        buffer.MessageMessageCount.ShouldBe((ulong) 3);
        buffer.MessageMessagesSize.ShouldBe((ulong) 15);

        var messages1 = await buffer.ReadAllAsync(token);
        var messages2 = await buffer.ReadAllAsync(token);

        messages1.ShouldNotBeEmpty();
        messages2.ShouldBeEmpty();
    }

    [Fact]
    public async Task Add_MaximumMessagesReached_NotAdded()
    {
        var config = new InputBufferConfiguration
        {
            MaxMessageCount = 2
        };

        var buffer = new InputBuffer(config);
        var token = CancellationToken.None;
        var headers = ReadOnlyDictionary<string, string>.Empty;
        var message = "hello";

        await buffer.TryAddAsync(message, headers, token);
        await buffer.TryAddAsync(message, headers, token);
        await buffer.TryAddAsync(message, headers, token);

        buffer.MessageMessageCount.ShouldBe((ulong) 2);
        buffer.MessageMessagesSize.ShouldBe((ulong) 10);
    }

    [Fact]
    public async Task Add_PayloadTooBig_NotAdded_Throws()
    {
        var config = new InputBufferConfiguration
        {
            MaxMessageCount = 2,
            MaxPayloadSizeBytes = 5,
            Mode = ConstraintViolationMode.ThrowException
        };

        var buffer = new InputBuffer(config);
        var token = CancellationToken.None;
        var headers = ReadOnlyDictionary<string, string>.Empty;
        var message = "hello-this-is-too-big";

        await Should.ThrowAsync<EdgeQueueInputException>(() => buffer.TryAddAsync(message, headers, token));
    }

    [Fact]
    public async Task Add_PayloadTooBig_NotAdded()
    {
        var config = new InputBufferConfiguration
        {
            MaxMessageCount = 2,
            MaxPayloadSizeBytes = 5,
            Mode = ConstraintViolationMode.Ignore
        };

        var buffer = new InputBuffer(config);
        var token = CancellationToken.None;
        var headers = ReadOnlyDictionary<string, string>.Empty;
        var message = "hello-this-is-too-big";

        var added = await buffer.TryAddAsync(message, headers, token);

        added.ShouldBeFalse();
    }

    [Fact]
    public async Task Add_MaximumCumulativePayloadSizeReached_NotAdded()
    {
        var config = new InputBufferConfiguration
        {
            MaxMessageSizeBytes = 10
        };

        var buffer = new InputBuffer(config);
        var token = CancellationToken.None;
        var headers = ReadOnlyDictionary<string, string>.Empty;
        var message = "hello";

        await buffer.TryAddAsync(message, headers, token);
        await buffer.TryAddAsync(message, headers, token);
        await buffer.TryAddAsync(message, headers, token);

        buffer.MessageMessageCount.ShouldBe((ulong) 2);
        buffer.MessageMessagesSize.ShouldBe((ulong) 10);
    }

    [Fact]
    public async Task Add_MaximumPayloadSizeReached_NotAdded()
    {
        var config = new InputBufferConfiguration
        {
            MaxPayloadSizeBytes = 4
        };

        var buffer = new InputBuffer(config);
        var token = CancellationToken.None;
        var headers = ReadOnlyDictionary<string, string>.Empty;
        var message = "hello";

        await buffer.TryAddAsync(message, headers, token);
        await buffer.TryAddAsync(message, headers, token);
        await buffer.TryAddAsync(message, headers, token);

        buffer.MessageMessageCount.ShouldBe((ulong) 0);
        buffer.MessageMessagesSize.ShouldBe((ulong) 0);
    }

    [Fact]
    public async Task PeekAll_MessagesAreNotRemoved()
    {
        var buffer = new InputBuffer(new InputBufferConfiguration());
        var token = CancellationToken.None;
        var headers = ReadOnlyDictionary<string, string>.Empty;

        await buffer.TryAddAsync("a", headers, token);
        await buffer.TryAddAsync("bb", headers, token);

        var first = await buffer.PeekAllAsync(token);
        var second = await buffer.PeekAllAsync(token);

        first.Select(m => m.Payload).ShouldBe(["a", "bb"]);
        second.Select(m => m.Payload).ShouldBe(["a", "bb"]);
        buffer.MessageMessageCount.ShouldBe((ulong) 2);
        buffer.MessageMessagesSize.ShouldBe((ulong) 3);
    }

    [Fact]
    public async Task Remove_OldestMessagesRemoved_CountersUpdated()
    {
        var buffer = new InputBuffer(new InputBufferConfiguration());
        var token = CancellationToken.None;
        var headers = ReadOnlyDictionary<string, string>.Empty;

        await buffer.TryAddAsync("a", headers, token);
        await buffer.TryAddAsync("bb", headers, token);
        await buffer.TryAddAsync("ccc", headers, token);
        await buffer.RemoveAsync(2, token);

        var remaining = await buffer.PeekAllAsync(token);

        remaining.Select(m => m.Payload).ShouldBe(["ccc"]);
        buffer.MessageMessageCount.ShouldBe((ulong) 1);
        buffer.MessageMessagesSize.ShouldBe((ulong) 3);
    }

    [Fact]
    public async Task Remove_AfterPeek_MessagesAddedMeanwhileAreKept()
    {
        var buffer = new InputBuffer(new InputBufferConfiguration());
        var token = CancellationToken.None;
        var headers = ReadOnlyDictionary<string, string>.Empty;

        await buffer.TryAddAsync("peeked", headers, token);

        var peeked = await buffer.PeekAllAsync(token);

        await buffer.TryAddAsync("added-meanwhile", headers, token);
        await buffer.RemoveAsync(peeked.Length, token);

        var remaining = await buffer.PeekAllAsync(token);

        remaining.Select(m => m.Payload).ShouldBe(["added-meanwhile"]);
    }

    [Fact]
    public async Task Remove_MoreThanBuffered_BufferEmptied()
    {
        var buffer = new InputBuffer(new InputBufferConfiguration());
        var token = CancellationToken.None;

        await buffer.TryAddAsync("a", ReadOnlyDictionary<string, string>.Empty, token);
        await buffer.RemoveAsync(5, token);

        (await buffer.PeekAllAsync(token)).ShouldBeEmpty();
        buffer.MessageMessageCount.ShouldBe((ulong) 0);
        buffer.MessageMessagesSize.ShouldBe((ulong) 0);
    }

    [Fact]
    public async Task Add_RemovedMessagesFreeCapacity()
    {
        var config = new InputBufferConfiguration { MaxMessageCount = 1 };
        var buffer = new InputBuffer(config);
        var token = CancellationToken.None;
        var headers = ReadOnlyDictionary<string, string>.Empty;

        var first = await buffer.TryAddAsync("a", headers, token);
        var whileFull = await buffer.TryAddAsync("b", headers, token);
        await buffer.RemoveAsync(1, token);
        var afterRemove = await buffer.TryAddAsync("c", headers, token);

        first.ShouldBeTrue();
        whileFull.ShouldBeFalse();
        afterRemove.ShouldBeTrue();
    }

    [Fact]
    public async Task Add_MultiByteCharacters_SizeCountedInUtf8Bytes()
    {
        var buffer = new InputBuffer(new InputBufferConfiguration());

        await buffer.TryAddAsync("čč", ReadOnlyDictionary<string, string>.Empty, CancellationToken.None);

        buffer.MessageMessagesSize.ShouldBe((ulong) 4);
    }

    [Fact]
    public async Task Add_MultiByteCharacters_CumulativeLimitEnforcedInBytes()
    {
        var buffer = new InputBuffer(new InputBufferConfiguration { MaxMessageSizeBytes = 10 });
        var headers = ReadOnlyDictionary<string, string>.Empty;

        var first = await buffer.TryAddAsync("ččččč", headers, CancellationToken.None);
        var second = await buffer.TryAddAsync("č", headers, CancellationToken.None);

        first.ShouldBeTrue();
        second.ShouldBeFalse();
        buffer.MessageMessagesSize.ShouldBe((ulong) 10);
    }

    [Fact]
    public async Task Add_HeadersCountedInSize()
    {
        var buffer = new InputBuffer(new InputBufferConfiguration());
        var headers = new ReadOnlyDictionary<string, string>(new Dictionary<string, string> { { "key", "čau" } });

        await buffer.TryAddAsync("hello", headers, CancellationToken.None);

        buffer.MessageMessagesSize.ShouldBe((ulong) 12);
    }

    [Fact]
    public async Task Remove_MultiByteMessagesWithHeaders_SizeBackToZero()
    {
        var buffer = new InputBuffer(new InputBufferConfiguration());
        var headers = new ReadOnlyDictionary<string, string>(new Dictionary<string, string> { { "klíč", "hodnota" } });

        await buffer.TryAddAsync("Žluťoučký kůň", headers, CancellationToken.None);
        await buffer.TryAddAsync("čč", ReadOnlyDictionary<string, string>.Empty, CancellationToken.None);
        await buffer.RemoveAsync(2, CancellationToken.None);

        buffer.MessageMessagesSize.ShouldBe((ulong) 0);
    }

    [Fact]
    public void MaxMessageSizeBytes_ReturnsBufferLimitNotPayloadLimit()
    {
        var buffer = new InputBuffer(new InputBufferConfiguration { MaxMessageSizeBytes = 1000, MaxPayloadSizeBytes = 10 });

        buffer.MaxMessageSizeBytes.ShouldBe((ulong) 1000);
    }

}
