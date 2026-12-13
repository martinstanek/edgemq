using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using EdgeMq.Model;

namespace EdgeMq.Api.Serialization;

[JsonSerializable(typeof(Queue))]
[JsonSerializable(typeof(QueueServer))]
[JsonSerializable(typeof(QueueRawMessage))]
[JsonSerializable(typeof(QueueRawMessage[]))]
[JsonSerializable(typeof(QueueEnqueueResult))]
[JsonSerializable(typeof(ImmutableArray<Queue>))]
[JsonSerializable(typeof(ImmutableArray<QueueRawMessage>))]
[JsonSerializable(typeof(ProblemDetails))]
internal partial class AppJsonSerializerContext : JsonSerializerContext { }