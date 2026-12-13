using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Model;

namespace EdgeMq.Service.Store.FileSystem;

public sealed class FileSystemMessageStore : IMessageStore
{
    public const string CorruptedFolderName = "corrupted";
    public const string TempFileExtension = ".tmp";
    public const int MaxCorruptedFiles = 10;
    private const int EdgeFileBufferSize = 4096;

    private readonly SortedDictionary<ulong, StoredFile> _messages = [];
    private readonly MessageStoreConfiguration _configuration;
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private readonly ILogger _logger;
    private ulong _currentCount;
    private ulong _currentSize;
    private ulong _currentId;
    private ulong _corruptedCount;

    public FileSystemMessageStore(MessageStoreConfiguration configuration)
        : this(configuration, NullLogger<FileSystemMessageStore>.Instance) { }

    public FileSystemMessageStore(MessageStoreConfiguration configuration, ILogger<FileSystemMessageStore> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public async Task InitAsync()
    {
        await _semaphore.WaitAsync();

        try
        {
            if (!Directory.Exists(_configuration.Path))
            {
                Directory.CreateDirectory(_configuration.Path);
            }

            _messages.Clear();
            _currentSize = 0;
            _currentCount = 0;

            DeleteTempFiles();

            foreach (var file in Directory.GetFiles(_configuration.Path))
            {
                if (!ulong.TryParse(Path.GetFileName(file), out var id))
                {
                    continue;
                }

                long bodyLength;

                try
                {
                    bodyLength = await ReadBodyLengthAsync(file);
                }
                catch (InvalidDataException exception)
                {
                    QuarantineFile(id, file, exception);
                    continue;
                }

                if (!_messages.TryAdd(id, new StoredFile(file, (ulong) bodyLength)))
                {
                    continue;
                }

                _currentSize += (ulong) bodyLength;
                _currentCount++;
            }

            _currentId = GetHighestId();
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task<int> AddMessagesAsync(ImmutableArray<StoreMessage> messages)
    {
        if (messages.Length == 0)
        {
            return 0;
        }

        await _semaphore.WaitAsync();

        try
        {
            var idBeforeBatch = _currentId;
            var writtenIds = new List<ulong>(messages.Length);

            try
            {
                foreach (var m in messages)
                {
                    var bytes = StoreMessageBinaryConverter.FromStoreMessage(m);
                    var bodyLength = (ulong) (bytes.Length - StoreMessageBinaryConverter.HeaderLength);

                    if (!Fits(bodyLength))
                    {
                        break;
                    }

                    _currentId++;

                    var path = GetMessagePath(_currentId);

                    await WriteAtomicallyAsync(path, bytes);

                    _messages.TryAdd(_currentId, new StoredFile(path, bodyLength));
                    _currentSize += bodyLength;
                    _currentCount++;
                    writtenIds.Add(_currentId);
                }
            }
            catch
            {
                RollBackBatch(writtenIds, idBeforeBatch);
                throw;
            }

            return writtenIds.Count;
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public Task<ImmutableArray<Message>> ReadMessagesAsync()
    {
        return ReadMessagesAsync(_configuration.DefaultBatchSize);
    }

    public async Task<ImmutableArray<Message>> ReadMessagesAsync(uint batchSize)
    {
        if (batchSize == 0)
        {
            return ImmutableArray<Message>.Empty;
        }

        var result = new List<Message>();

        await _semaphore.WaitAsync();

        try
        {
            while (result.Count < batchSize)
            {
                var candidates = _messages
                    .Skip(result.Count)
                    .Take((int) batchSize - result.Count)
                    .ToArray();

                if (candidates.Length == 0)
                {
                    break;
                }

                foreach (var (id, file) in candidates)
                {
                    var message = await TryReadMessageAsync(id, file);

                    if (message is not null)
                    {
                        result.Add(message);
                    }
                }
            }

            return result.ToImmutableArray();
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task DeleteMessagesAsync(ImmutableArray<ulong> messageIds)
    {
        if (messageIds.Length == 0)
        {
            return;
        }

        await _semaphore.WaitAsync();

        try
        {
            var highestIdDeleted = false;

            foreach (var messageId in messageIds)
            {
                if (!_messages.TryGetValue(messageId, out var file))
                {
                    continue;
                }

                highestIdDeleted |= messageId == _currentId;

                File.Delete(file.Path);

                RemoveFromIndex(messageId);
            }

            if (highestIdDeleted)
            {
                _currentId = GetHighestId();
            }
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public bool ExceedsCapacity(StoreMessage message)
    {
        var bodyLength = (ulong) (StoreMessageBinaryConverter.FromStoreMessage(message).Length - StoreMessageBinaryConverter.HeaderLength);

        return bodyLength > _configuration.MaxMessageSizeBytes;
    }

    private async Task<Message?> TryReadMessageAsync(ulong id, StoredFile file)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(file.Path);
            var storeMessage = StoreMessageBinaryConverter.FromBytes(bytes);

            return new Message
            {
                Id = id,
                BatchId = Guid.Empty,
                Payload = storeMessage.Payload,
                Headers = storeMessage.Headers
            };
        }
        catch (InvalidDataException exception)
        {
            QuarantineFile(id, file.Path, exception);
        }
        catch (FileNotFoundException)
        {
            _logger.LogWarning("Message {MessageId} in {StorePath} disappeared from the disk, skipping it", id, _configuration.Path);

            RemoveFromIndex(id);
        }

        return null;
    }

    private void QuarantineFile(ulong id, string path, Exception reason)
    {
        RemoveFromIndex(id);

        _corruptedCount++;

        _logger.LogWarning(reason, "Message {MessageId} in {StorePath} is corrupted and was moved to the {Folder} folder", id, _configuration.Path, CorruptedFolderName);

        try
        {
            var corruptedFolder = Path.Combine(_configuration.Path, CorruptedFolderName);

            Directory.CreateDirectory(corruptedFolder);
            File.Move(path, Path.Combine(corruptedFolder, $"{DateTime.UtcNow:yyyyMMddHHmmssfffffff}-{id}"), overwrite: true);

            PruneCorruptedFolder(corruptedFolder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(exception, "Corrupted message {MessageId} in {StorePath} could not be moved, deleting it", id, _configuration.Path);

            TryDelete(path);
        }
    }

    private void DeleteTempFiles()
    {
        foreach (var file in Directory.GetFiles(_configuration.Path, "*" + TempFileExtension))
        {
            TryDelete(file);
        }
    }

    private void RollBackBatch(List<ulong> writtenIds, ulong idBeforeBatch)
    {
        foreach (var id in writtenIds)
        {
            if (!_messages.TryGetValue(id, out var file))
            {
                continue;
            }

            TryDelete(file.Path);
            RemoveFromIndex(id);
        }

        var failedPath = GetMessagePath(idBeforeBatch + (ulong) writtenIds.Count + 1);

        TryDelete(failedPath + TempFileExtension);

        if (File.Exists(failedPath))
        {
            TryDelete(failedPath);
        }

        _currentId = idBeforeBatch;
    }

    private void RemoveFromIndex(ulong id)
    {
        if (!_messages.Remove(id, out var file))
        {
            return;
        }

        _currentCount--;
        _currentSize -= file.Size;
    }

    private bool Fits(ulong size)
    {
        return _currentCount < _configuration.MaxMessageCount && _currentSize + size <= _configuration.MaxMessageSizeBytes;
    }

    private string GetMessagePath(ulong id)
    {
        return Path.Combine(_configuration.Path, id.ToString());
    }

    private ulong GetHighestId()
    {
        return _messages.Count == 0 ? 0 : _messages.Keys.Last();
    }

    private static async Task<long> ReadBodyLengthAsync(string file)
    {
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous);

        var start = new byte[StoreMessageBinaryConverter.HeaderLength];
        var read = await stream.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false);

        return StoreMessageBinaryConverter.GetBodyLength(start.AsSpan(0, read), stream.Length);
    }

    private static async Task WriteAtomicallyAsync(string path, byte[] bytes)
    {
        var tempPath = path + TempFileExtension;

        await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: EdgeFileBufferSize, FileOptions.Asynchronous))
        {
            await stream.WriteAsync(bytes);

            stream.Flush(flushToDisk: true);
        }

        File.Move(tempPath, path, overwrite: true);
    }

    private static void PruneCorruptedFolder(string corruptedFolder)
    {
        var surplus = Directory.GetFiles(corruptedFolder)
            .Order(StringComparer.Ordinal)
            .SkipLast(MaxCorruptedFiles);

        foreach (var file in surplus)
        {
            TryDelete(file);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    public bool IsFull => _currentCount >= _configuration.MaxMessageCount || _currentSize >= _configuration.MaxMessageSizeBytes;

    public ulong MessageCount => _currentCount;

    public ulong MessageSizeBytes => _currentSize;

    public ulong CurrentId => _currentId;

    public ulong CorruptedMessageCount => _corruptedCount;

    public ulong MaxMessageCount => _configuration.MaxMessageCount;

    public ulong MaxMessageSizeBytes => _configuration.MaxMessageSizeBytes;

    private sealed record StoredFile(string Path, ulong Size);
}