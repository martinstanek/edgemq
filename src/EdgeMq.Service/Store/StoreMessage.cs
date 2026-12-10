using System.Collections.Generic;
using System.Collections.ObjectModel;
using EdgeMq.Service.Model;
using EdgeMq.Service.Support;

namespace EdgeMq.Service.Store;

public sealed record StoreMessage
{
    public string Payload { get; init; } = string.Empty;

    public IReadOnlyDictionary<string, string> Headers { get; init; } =  ReadOnlyDictionary<string, string>.Empty;

    public ulong GetMessageSizeBytes()
    {
        return MessageSize.GetSizeBytes(Payload, Headers);
    }
}