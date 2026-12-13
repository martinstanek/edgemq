## The EdgeMq

 *... a simple (like seriously and naively simple), lightweight queue designed to have a minimal memory footprint*

Multi producer, single consumer & plenty of space for improvements.

![logo](https://github.com/martinstanek/edgemq/blob/main/misc/logo.svg?raw=true)

[![Build status](https://awitec.visualstudio.com/Awitec/_apis/build/status/awitec.edgemq)](https://awitec.visualstudio.com/Awitec/_build/latest?definitionId=52)
[![NuGet](https://img.shields.io/nuget/v/Awitec.EdgeMq.Client.svg)](https://www.nuget.org/packages/Awitec.EdgeMq.Client)
[![NuGet](https://img.shields.io/nuget/v/Awitec.EdgeMq.TestContainer.svg)](https://www.nuget.org/packages/Awitec.EdgeMq.TestContainer)
![Docker Image Version](https://img.shields.io/docker/v/awitec/edgemq)

![logo](https://github.com/martinstanek/edgemq/blob/main/misc/ui.png?raw=true)

### Producer

```csharp
var httpClient = new HttpClient { BaseAddress = new Uri("http://localhost:2323") };
var config = new EdgeMqClientConfiguration { ApiKey = "123" };
var edgeMqClient = new EdgeMqClient(httpClient, config);

await edgeMqClient.EnqueueAsync("test-queue", "hello world!", CancellationToken.None);
```

Message headers travel as HTTP headers named `X-EdgeMq-<key>`. The server matches the prefix in any letter case. Behind an HTTP/2 proxy, header names arrive in lower case, so use lower-case keys if their case matters.

### Consumer

```csharp
var httpClient = new HttpClient { BaseAddress = new Uri("http://localhost:2323") };
var config = new EdgeMqClientConfiguration { ApiKey = "123" };
var edgeMqClient = new EdgeMqClient(httpClient, config);

await edgeMqClient.DequeueAsync("test-queue", batch, timeOut: TimeSpan.FromSeconds(1), messages =>
{
    foreach (var message in messages)
    {
        Console.WriteLine(message.Payload);
    }

    return Task.CompletedTask;

}, CancellationToken.None);
```

The batch is acknowledged only after the callback completes within `timeOut`. If it takes longer, `DequeueAsync` throws a `TimeoutException`, the batch stays in the queue and is delivered again on the next call. The callback itself is not stopped, so make sure the cloud side can handle a duplicate.

### Server

```
UI -> http://localhost:2323/
OpenApi -> http://localhost:2323/openapi/v1.json
Scalar -> http://localhost:2323/scalar/
API -> http://localhost:2323/v1/queues
```
### Docker

Available Docker Tags: https://hub.docker.com/repository/docker/awitec/edgemq/tags

### Compose

```yml
services:

  edgemq:
    hostname: edgemq
    container_name: edgemq
    image: "awitec/edgemq:latest-arm64"
    ports:
      - 2323:2323
    environment:
      - EDGEMQ_APIKEY=123
      - EDGEMQ_PATH=/data/queues
      - EDGEMQ_QUEUES=queue1, queue2
      - EDGEMQ_STOREMODE=FileSystem
      - EDGEMQ_CONSTRAINTSMODE=Ignore
      - EDGEMQ_STOREFAILUREMODE=Ignore
      - EDGEMQ_MAXCOUNT=100000
      - EDGEMQ_MAXSIZEBYTES=10485760
      - EDGEMQ_MAXBUFFERCOUNT=1000
      - EDGEMQ_MAXBUFFERSIZEBYTES=1048576
      - EDGEMQ_PAYLOADSIZEBYTES=1024
      - EDGEMQ_BATCHSIZE=100
    volumes:
      - edgemqdata:/data
      - /etc/localtime:/etc/localtime:ro
    restart: unless-stopped

volumes:
  edgemqdata:
```

When no env. vars provided, the server will default to InMemory mode without any API key.

With `EDGEMQ_APIKEY` set, every request that reads or changes messages must send the key in the `X-Api-Key` header. Listing the queues (`GET /v1/queues`) and the stats (`GET /v1/queues/{name}/stats`) stay open, because the dashboard reads them from the browser.

The server reads at most `EDGEMQ_PAYLOADSIZEBYTES` of a request body. A larger body is rejected like any other message that is too big (`added: false`, or 422 with `EDGEMQ_CONSTRAINTSMODE=Fail`) without being loaded into memory.

### Browser access (CORS)

The dashboard is served by the server itself, so it needs no CORS. By default no other website may call the API from a browser. To allow a web page hosted elsewhere, list its origins in `EDGEMQ_CORSORIGINS`, separated by commas (for example `http://grafana.local:3000`). `*` allows any origin. CORS only limits browsers; other clients such as the cloud publisher are not affected.

### Store failures

`EDGEMQ_STOREFAILUREMODE` controls what happens when a queue cannot persist incoming messages (e.g. the disk is full or the queue folder is not writable):

- `Ignore` (default): the error is logged and counted in the queue stats (`processingErrors`), the messages stay in the input buffer and storing is retried. Once the buffer is full, new messages are rejected by the input constraints.
- `Fail`: the queue is faulted. The server does not start if a store cannot be initialized, and once a write fails, the queue rejects new messages with `503 Service Unavailable` and reports `isFaulted` in its stats. Messages already stored can still be dequeued. Restart the server once the cause is fixed.

Values are case-insensitive; the server refuses to start on any other value.

Reaching the configured limits (`EDGEMQ_MAXCOUNT`, `EDGEMQ_MAXSIZEBYTES`) is not a store failure: incoming messages wait in the input buffer until space is freed, and once the buffer is full, new messages are handled according to `EDGEMQ_CONSTRAINTSMODE`.

The store never goes over these limits: it stores only the messages that still fit, in order, and the rest wait in the buffer. A single message larger than the whole `EDGEMQ_MAXSIZEBYTES` limit could never be stored, so it is dropped, logged and counted in the queue stats (`droppedMessages`).

Note that the server confirms an enqueue once the message is in the in-memory input buffer, before it is written to the store.

### Corrupted messages

Each message file is written to a temporary file, flushed to disk and then renamed, and it carries its length and a CRC32 checksum. If a file is still damaged, for example by a power loss or a failing drive, the queue does not stop: the message is skipped, moved to the `corrupted` folder of the queue (the newest 10 are kept) and counted in the queue stats (`corruptedMessages`). This happens in both store failure modes.

### Testing

The test container NuGet can be used for the derived integration tests, (the default architecture is arm64) ie.:

```csharp
[Fact]
public async Task GetClient_ContainerIsCreated_ClientReturned()
{
    await using var testContainer = new EdgeQueueTestContainer();

    if (!await testContainer.IsTestable())
    {
        return;
    }

    var client = await testContainer.GetClientAsync(
            testContainerName: "my-test-container", 
            testQueueName: "my-test-queue", 
            EdgeQueueTestContainer.ImageArchitecture.Amd64);
     
    var queues = await client.GetQueuesAsync(CancellationToken.None);

    queues.Queues.ShouldNotBeEmpty();
}
```


Happy Queueing,\
Martin