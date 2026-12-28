using System.Collections.Immutable;
using EdgeMq.Service.Configuration;

namespace EdgeMq.InProcess;

public sealed record EdgeMqEngineConfiguration
{
    public required ImmutableArray<string> Queues { get; init; }

    public bool IsInMemory { get; init; }

    /// <summary>Root directory of the file store, each queue gets a subdirectory. Unused in memory.</summary>
    public string Path { get; init; } = Constants.DefaultRootPath;

    public ulong MaxMessageCount { get; init; } = Constants.DefaultMaxMessageCount;

    public ulong MaxMessageSizeBytes { get; init; } = Constants.DefaultMaxMessageSizeBytes;

    public ulong MaxBufferMessageCount { get; init; } = Constants.DefaultBufferMaxMessageCount;

    public ulong MaxBufferMessageSizeBytes { get; init; } = Constants.DefaultBufferMaxMessageSizeBytes;

    public ulong MaxPayloadSizeBytes { get; init; } = Constants.DefaultMaxPayloadSizeBytes;

    /// <summary>What happens to a message which does not fit the limits.</summary>
    public ConstraintViolationMode ConstraintsMode { get; init; } = ConstraintViolationMode.Ignore;

    public StoreFailureMode StoreFailureMode { get; init; } = StoreFailureMode.Ignore;
}
