using System.Text;
using System.Diagnostics;

namespace EdgeMq.TestContainer.Docker;

public sealed class DockerService : IDockerService
{
    private const string EdgeDockerFileName = "docker";

    public async Task StartContainerAsync(
        string fullImageName,
        string containerName,
        bool hostNetwork,
        IReadOnlyDictionary<ushort, ushort> ports,
        IReadOnlyDictionary<string, string> volumes,
        IReadOnlyDictionary<string, string> variables,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullImageName);
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);

        var commandArguments = new StringBuilder($"container create --name {containerName}");

        if (hostNetwork)
        {
            commandArguments.Append(" --network=host");
        }

        commandArguments.Append(string.Join(' ', ports.Select(p => $" -p {p.Key}:{p.Value}")));
        commandArguments.Append(string.Join(' ', volumes.Select(v => $" -v \"{v.Key}:{v.Value}\"")));
        commandArguments.Append(string.Join(' ', variables.Select(e => $" -e \"{e.Key}={e.Value}\"")));
        commandArguments.Append($" {fullImageName}");

        var containerId = await RunDockerProcessAsync(commandArguments.ToString(), cancellationToken);
        var start = await RunProcessAsync(EdgeDockerFileName, $"container start {containerId}", cancellationToken);

        if (start.ExitCode != 0)
        {
            await RunProcessAsync(EdgeDockerFileName, $"container rm {containerId}", CancellationToken.None);

            throw new InvalidOperationException($"The container {containerName} could not be started: {start.Error}");
        }
    }

    public async Task<bool> IsDockerRunningAsync(CancellationToken cancellationToken)
    {
        using var limitedTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        limitedTokenSource.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            var stats = await GetDockerProcessesAsync(limitedTokenSource.Token);

            return !string.IsNullOrWhiteSpace(stats);
        }
        catch
        {
            return false;
        }
    }

    public Task<string> PullImageAsync(string fullImageName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullImageName);

        return RunDockerProcessAsync($"pull {fullImageName}", cancellationToken);
    }

    public async Task RemoveContainerAsync(string fullImageName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullImageName);

        var ids = await GetContainerIdsAsync(fullImageName, cancellationToken);

        if (string.IsNullOrWhiteSpace(ids))
        {
            return;
        }

        await RunDockerProcessAsync($"container rm {ids}", cancellationToken);
    }

    public async Task StopContainerAsync(string fullImageName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullImageName);

        var ids = await GetContainerIdsAsync(fullImageName, cancellationToken);

        if (string.IsNullOrWhiteSpace(ids))
        {
            return;
        }

        await RunDockerProcessAsync($"container stop {ids}", cancellationToken);
    }

    public Task RemoveImageAsync(string fullImageName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullImageName);

        return RunDockerProcessAsync($"image rm {fullImageName}", cancellationToken);
    }

    private static async Task<string> GetContainerIdsAsync(string fullImageName, CancellationToken cancellationToken)
    {
        var output = await RunDockerProcessAsync($"ps -a -q --filter ancestor=\"{fullImageName}\"", cancellationToken);
        var ids = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return string.Join(' ', ids);
    }

    private static Task<string> GetDockerProcessesAsync(CancellationToken cancellationToken)
    {
        return RunDockerProcessAsync("ps", cancellationToken);
    }

    private static async Task<string> RunDockerProcessAsync(string arguments, CancellationToken cancellationToken)
    {
        var result = await RunProcessAsync(EdgeDockerFileName, arguments, cancellationToken);

        return result.ExitCode != 0
            ? throw new InvalidOperationException($"docker {arguments} failed with exit code {result.ExitCode}: {result.Error}")
            : result.Output;
    }

    private static async Task<ProcessResult> RunProcessAsync(string name, string arguments, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo
        {
            FileName = name,
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var process = Process.Start(info);

        if (process is null)
        {
            throw new InvalidOperationException($"{name} could not be executed");
        }

        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken);

        return new ProcessResult(process.ExitCode, (await output).Trim(), (await error).Trim());
    }

    private sealed record ProcessResult(int ExitCode, string Output, string Error);
}