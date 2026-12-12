using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using EdgeMq.Service.Support;

namespace EdgeMq.Service.Store.FileSystem;

public static class StoreMessageBinaryConverter
{
    public const int HeaderLength = 12;

    private const byte EdgeChunkDelimiter = 0xFF;
    private const byte EdgeFormatMarker = 0xFE;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static ReadOnlySpan<byte> Magic => [EdgeFormatMarker, (byte) 'E', (byte) 'Q', 0x02];

    public static byte[] FromStoreMessage(StoreMessage message)
    {
        var body = EncodeBody(message);
        var bytes = new byte[HeaderLength + body.Length];

        Magic.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), Crc32.Compute(body));
        body.CopyTo(bytes.AsSpan(HeaderLength));

        return bytes;
    }

    public static StoreMessage FromBytes(byte[] bytes)
    {
        var bodyLength = GetBodyLength(bytes, bytes.Length);
        var body = bytes.AsSpan(HeaderLength, (int) bodyLength);
        var expectedChecksum = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8));

        return Crc32.Compute(body) != expectedChecksum
            ? throw Corrupted("the checksum does not match")
            : DecodeBody(body);
    }

    public static long GetBodyLength(ReadOnlySpan<byte> fileStart, long fileLength)
    {
        if (fileLength < HeaderLength || fileStart.Length < HeaderLength)
        {
            throw Corrupted("the header is incomplete");
        }

        if (!fileStart[..Magic.Length].SequenceEqual(Magic))
        {
            throw Corrupted("the file does not start with a known format header");
        }

        var bodyLength = BinaryPrimitives.ReadInt32LittleEndian(fileStart[4..]);

        if (bodyLength < 0 || bodyLength != fileLength - HeaderLength)
        {
            throw Corrupted($"the file has {fileLength - HeaderLength} body bytes, but the header says {bodyLength}");
        }

        return bodyLength;
    }

    private static byte[] EncodeBody(StoreMessage message)
    {
        var body = new List<byte>();

        foreach (var messageHeader in message.Headers)
        {
            body.AddRange(Encoding.UTF8.GetBytes(messageHeader.Key));
            body.Add(EdgeChunkDelimiter);
            body.AddRange(Encoding.UTF8.GetBytes(messageHeader.Value));
            body.Add(EdgeChunkDelimiter);
        }

        body.AddRange(Encoding.UTF8.GetBytes(message.Payload));

        return body.ToArray();
    }

    private static StoreMessage DecodeBody(ReadOnlySpan<byte> body)
    {
        var chunks = new List<string>();

        try
        {
            var start = 0;

            for (var i = 0; i <= body.Length; i++)
            {
                if (i < body.Length && body[i] != EdgeChunkDelimiter)
                {
                    continue;
                }

                chunks.Add(StrictUtf8.GetString(body[start..i]));
                start = i + 1;
            }
        }
        catch (DecoderFallbackException exception)
        {
            throw Corrupted("the file is not valid UTF-8", exception);
        }

        if (chunks.Count % 2 == 0)
        {
            throw Corrupted("a header is incomplete");
        }

        var payload = chunks[^1];
        var headers = new Dictionary<string, string>();

        for (var i = 0; i < chunks.Count - 1; i += 2)
        {
            if (!headers.TryAdd(chunks[i], chunks[i + 1]))
            {
                throw Corrupted($"the header {chunks[i]} is duplicated");
            }
        }

        return new StoreMessage
        {
            Payload = payload,
            Headers = headers
        };
    }

    private static InvalidDataException Corrupted(string reason, Exception? innerException = null)
    {
        return new InvalidDataException($"The stored message is corrupted: {reason}.", innerException);
    }
}