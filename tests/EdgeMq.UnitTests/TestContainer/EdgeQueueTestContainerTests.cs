using System.Threading;
using System.Threading.Tasks;
using EdgeMq.TestContainer;
using Shouldly;
using Xunit;

namespace EdgeMq.UnitTests.TestContainer;

public sealed class EdgeQueueTestContainerTests
{
    [Fact]
    public async Task GetClient_ContainerIsCreated_ClientReturned()
    {
        await using var testContainer = new EdgeQueueTestContainer();

        if (!await testContainer.IsTestable())
        {
            return;
        }

        var client = await testContainer.GetClientAsync(testContainerName: "edge-mq-test", architecture: EdgeQueueTestContainer.ImageArchitecture.Amd64);
        var queues = await client.GetQueuesAsync(CancellationToken.None);

        queues.Queues.ShouldNotBeEmpty();
    }
}