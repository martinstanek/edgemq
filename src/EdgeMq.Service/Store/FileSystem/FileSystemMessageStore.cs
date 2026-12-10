using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EdgeMq.Service.Configuration;
using EdgeMq.Service.Model;

namespace EdgeMq.Service.Store.FileSystem;

public sealed class FileSystemMessageStore : IMessageStore
{
    private readonly SortedDictionary<ulong, FileInfo> _messages = [];
    private readonly MessageStoreConfiguration _configuration;
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private ulong _currentCount;
    private ulong _currentSize;
    private ulong _currentId;

    public FileSystemMessageStore(MessageStoreConfiguration configuration)
    {
        _configuration = configuration;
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

            var files = Directory.GetFiles(_configuration.Path);

            foreach (var file in files)
            {
                if (!ulong.TryParse(Path.GetFileName(file), out var id))
                {
                    continue;
                }

                var info = new FileInfo(file);

                if (!_messages.TryAdd(id, info))
                {
                    continue;
                }

                _currentSize += (ulong) info.Length;
                _currentCount++;
            }

            _currentId = GetHighestId();
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task<bool> AddMessagesAsync(ImmutableArray<StoreMessage> messages)
    {
        if (messages.Length == 0)
        {
            return false;
        }

        await _semaphore.WaitAsync();

        try
        {
            if (IsFull)
            {
                return false;
            }

            var idBeforeBatch = _currentId;
            var writtenIds = new List<ulong>(messages.Length);

            try
            {
                foreach (var m in messages)
                {
                    _currentId++;

                    var path = Path.Combine(_configuration.Path, _currentId.ToString());

                    await File.WriteAllBytesAsync(path, StoreMessageBinaryConverter.FromStoreMessage(m));

                    var info = new FileInfo(path);

                    _messages.TryAdd(_currentId, info);
                    _currentSize += (ulong) info.Length;
                    _currentCount++;
                    writtenIds.Add(_currentId);
                }
            }
            catch
            {
                RollBackBatch(writtenIds, idBeforeBatch);
                throw;
            }
        }
        finally
        {
            _semaphore.Release();
        }

        return true;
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
            var files = _messages.Take((int) batchSize).ToArray();

            foreach (var file in files)
            {
                var bytes = await File.ReadAllBytesAsync(file.Value.FullName);
                var storeMessage = StoreMessageBinaryConverter.FromBytes(bytes);
                var message = new Message
                {
                    Id = file.Key,
                    BatchId = Guid.Empty,
                    Payload = storeMessage.Payload,
                    Headers = storeMessage.Headers
                };

                result.Add(message);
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
                if (!_messages.TryGetValue(messageId, out var info))
                {
                    continue;
                }

                highestIdDeleted |= messageId == _currentId;

                File.Delete(info.FullName);

                _messages.Remove(messageId);
                _currentCount--;
                _currentSize -= (ulong) info.Length;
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

    private void RollBackBatch(List<ulong> writtenIds, ulong idBeforeBatch)
    {
        foreach (var id in writtenIds)
        {
            if (!_messages.Remove(id, out var info))
            {
                continue;
            }

            File.Delete(info.FullName);

            _currentCount--;
            _currentSize -= (ulong) info.Length;
        }

        var failedPath = Path.Combine(_configuration.Path, (idBeforeBatch + (ulong) writtenIds.Count + 1).ToString());

        if (File.Exists(failedPath))
        {
            File.Delete(failedPath);
        }

        _currentId = idBeforeBatch;
    }

    private ulong GetHighestId()
    {
        return _messages.Count == 0 ? 0 : _messages.Keys.Last();
    }

    public bool IsFull => _currentCount >= _configuration.MaxMessageCount || _currentSize >= _configuration.MaxMessageSizeBytes;

    public ulong MessageCount => _currentCount;

    public ulong MessageSizeBytes => _currentSize;

    public ulong CurrentId => _currentId;

    public ulong MaxMessageCount => _configuration.MaxMessageCount;

    public ulong MaxMessageSizeBytes => _configuration.MaxMessageSizeBytes;
}