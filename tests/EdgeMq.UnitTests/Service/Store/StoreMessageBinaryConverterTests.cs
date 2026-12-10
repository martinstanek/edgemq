using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EdgeMq.Service.Store;
using EdgeMq.Service.Store.FileSystem;
using EdgeMq.Service.Support;
using Shouldly;
using Xunit;

namespace EdgeMq.UnitTests.Service.Store;

public sealed class StoreMessageBinaryConverterTests
{
    [Fact]
    public void FromStoreMessage_ToStoreMessage_HeadersProvided_MessagesEqual()
    {
        const string unicodePayload = "This a unicode text: Žluťoučký kůň";
        var headers = new Dictionary<string, string> { {"key1", "value1" }, {"key2", "čačača"} };

        var storeMessage = new StoreMessage
        {
            Payload = unicodePayload,
            Headers = headers
        };

        var bytes = StoreMessageBinaryConverter.FromStoreMessage(storeMessage);
        var message = StoreMessageBinaryConverter.FromBytes(bytes);

        message.Payload.ShouldBe(storeMessage.Payload);
        message.Headers["key1"].ShouldBe("value1");
        message.Headers["key2"].ShouldBe("čačača");
    }

    [Fact]
    public void FromStoreMessage_ToStoreMessage_HeadersNotProvided_MessagesEqual()
    {
        const string unicodePayload = "This a unicode text: Žluťoučký kůň";

        var storeMessage = new StoreMessage
        {
            Payload = unicodePayload
        };

        var bytes = StoreMessageBinaryConverter.FromStoreMessage(storeMessage);
        var message = StoreMessageBinaryConverter.FromBytes(bytes);

        message.Payload.ShouldBe(storeMessage.Payload);
        message.Headers.ShouldBeEmpty();
    }

    [Fact]
    public void FromStoreMessage_VersionedHeaderWritten()
    {
        var bytes = StoreMessageBinaryConverter.FromStoreMessage(new StoreMessage { Payload = "hello" });

        bytes[0].ShouldBe((byte) 0xFE);
        bytes.Length.ShouldBe(StoreMessageBinaryConverter.HeaderLength + 5);
        StoreMessageBinaryConverter.GetBodyLength(bytes, bytes.Length).ShouldBe(5);
    }

    [Fact]
    public void FromBytes_VersionedFileCutAtAnyPoint_Throws()
    {
        var bytes = StoreMessageBinaryConverter.FromStoreMessage(new StoreMessage
        {
            Payload = "payload",
            Headers = new Dictionary<string, string> { { "key", "value" } }
        });

        for (var length = 0; length < bytes.Length; length++)
        {
            var truncated = bytes[..length];

            Should.Throw<InvalidDataException>(() => StoreMessageBinaryConverter.FromBytes(truncated), $"cut at {length} bytes");
        }
    }

    [Fact]
    public void FromBytes_VersionedFileWithFlippedBit_Throws()
    {
        var bytes = StoreMessageBinaryConverter.FromStoreMessage(new StoreMessage
        {
            Payload = "payload",
            Headers = new Dictionary<string, string> { { "key", "value" } }
        });

        for (var index = StoreMessageBinaryConverter.HeaderLength; index < bytes.Length; index++)
        {
            var corrupted = bytes.ToArray();
            corrupted[index] ^= 0x01;

            Should.Throw<InvalidDataException>(() => StoreMessageBinaryConverter.FromBytes(corrupted), $"bit flipped at {index}");
        }
    }

    [Fact]
    public void FromBytes_VersionedFileWithZeroFilledBody_Throws()
    {
        var bytes = StoreMessageBinaryConverter.FromStoreMessage(new StoreMessage { Payload = "payload" });

        Array.Clear(bytes, StoreMessageBinaryConverter.HeaderLength, bytes.Length - StoreMessageBinaryConverter.HeaderLength);

        Should.Throw<InvalidDataException>(() => StoreMessageBinaryConverter.FromBytes(bytes));
    }

    [Fact]
    public void FromBytes_UnknownFormatVersion_Throws()
    {
        var bytes = StoreMessageBinaryConverter.FromStoreMessage(new StoreMessage { Payload = "payload" });

        bytes[3] = 0x7F;

        Should.Throw<InvalidDataException>(() => StoreMessageBinaryConverter.FromBytes(bytes));
    }

    [Theory]
    [MemberData(nameof(FilesWithoutFormatHeader))]
    public void FromBytes_FileWithoutFormatHeader_Throws(string description, byte[] bytes)
    {
        Should.Throw<InvalidDataException>(() => StoreMessageBinaryConverter.FromBytes(bytes), description);
    }

    [Fact]
    public void GetBodyLength_EmptyFile_Throws()
    {
        Should.Throw<InvalidDataException>(() => StoreMessageBinaryConverter.GetBodyLength([], 0));
    }

    [Fact]
    public void GetBodyLength_VersionedFileShorterThanHeaderSays_Throws()
    {
        var bytes = StoreMessageBinaryConverter.FromStoreMessage(new StoreMessage { Payload = "payload" });

        Should.Throw<InvalidDataException>(() => StoreMessageBinaryConverter.GetBodyLength(bytes, bytes.Length - 1));
    }

    [Fact]
    public void Crc32_KnownValue()
    {
        Crc32.Compute("123456789"u8).ShouldBe(0xCBF43926u);
    }

    public static TheoryData<string, byte[]> FilesWithoutFormatHeader => new()
    {
        { "empty file", [] },
        { "old format without headers", "payload"u8.ToArray() },
        { "old format with headers", [.."key"u8, 0xFF, .."value"u8, 0xFF, .."payload"u8] },
        { "old format cut inside a header", [.."key"u8, 0xFF, .."val"u8] },
        { "zero-filled file", new byte[16] },
        { "only part of the marker", [0xFE, (byte) 'E'] }
    };
}