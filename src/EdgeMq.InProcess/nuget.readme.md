# Awitec.EdgeMq.InProcess

Runs the EdgeMQ queue engine inside your process. Producers and consumers use the same `IEdgeMqClient`
as with the server, without HTTP.

```csharp
await using var engine = await EdgeMqEngine.StartAsync(new EdgeMqEngineConfiguration
{
    Queues = ["orders", "orders-export"],
    Path = "/data/queues"   // or IsInMemory = true
});

await engine.Client.EnqueueAsync("orders", "payload");
```

- Create **one** engine per process and hand its `Client` to everything that needs it.
- Queue names have 2 to 64 characters: letters, digits and `-`.
- A stored message becomes readable shortly after it is enqueued, as with the server.
- Errors are reported as `EdgeClientException` with the status code the server would return.
