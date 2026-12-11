using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using PawlyCAT.Core;
using PawlyCAT.Core.Ipc;
using PawlyCAT.Core.Commands;

namespace PawlyCAT.Tests;

public sealed class AgentIpcTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PawlyCAT.Tests", Guid.NewGuid().ToString("N"));
    private PawlyCATRuntime Runtime() => new(Path.Combine(_directory, "host.db"));

    [Fact]
    public async Task ReadsAndApprovedWritesUseHostAndExactInput()
    {
        var runtime = Runtime();
        string? command = null, input = null;
        await using var server = AgentIpcServer.Start(runtime, (name, json, _) =>
        {
            command = name; input = json;
            return Task.FromResult(true);
        });
        if (OperatingSystem.IsMacOS())
        {
            Assert.True(Path.IsPathFullyQualified(server.PipeName));
            Assert.InRange(Encoding.UTF8.GetByteCount(server.PipeName), 1, 103);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(Path.GetDirectoryName(server.PipeName)!));
        }
        var read = await AgentIpcClient.ExecuteAsync(server.PipeName, server.Capability, "project.list", "{}");
        Assert.True(read.Success);
        Assert.Null(command);
        const string json = "{ \"name\":\"Bridge\", \"sourceLang\":\"en\", \"targetLang\":\"fr\" }";
        var write = await AgentIpcClient.ExecuteAsync(server.PipeName, server.Capability, "project.create", json);
        Assert.True(write.Success);
        Assert.Equal("project.create", command);
        Assert.Equal(json, input);
        var after = await runtime.Commands.ExecuteJsonAsync("project.list", "{}");
        Assert.Single(after.Data!.Value.EnumerateArray());
    }

    [Fact]
    public async Task DenialInvalidTokenUnknownAndReplayNeverExecute()
    {
        var runtime = Runtime();
        var calls = 0;
        await using var server = AgentIpcServer.Start(runtime, (_, _, _) => { calls++; return Task.FromResult(false); });
        const string input = "{\"name\":\"No\",\"sourceLang\":\"en\",\"targetLang\":\"fr\"}";
        var invalid = await AgentIpcClient.ExecuteAsync(server.PipeName, new string('0', 64), "project.create", input);
        Assert.Equal("unauthorized", invalid.Error!.Code);
        var unknown = await AgentIpcClient.ExecuteAsync(server.PipeName, server.Capability, "unknown", "{}");
        Assert.Equal("command_not_found", unknown.Error!.Code);
        var id = Guid.NewGuid().ToString("N");
        Assert.Equal("permission_denied", await Raw(server, id, input));
        Assert.Equal("replay_rejected", await Raw(server, id, input));
        Assert.Equal(1, calls);
        var list = await runtime.Commands.ExecuteJsonAsync("project.list", "{}");
        Assert.Empty(list.Data!.Value.EnumerateArray());
    }

    [Fact]
    public async Task ApprovalFailureDoesNotExecute()
    {
        var runtime = Runtime();
        await using var server = AgentIpcServer.Start(runtime, (_, _, _) => throw new InvalidOperationException());
        var result = await AgentIpcClient.ExecuteAsync(server.PipeName, server.Capability, "project.create",
            "{\"name\":\"No\",\"sourceLang\":\"en\",\"targetLang\":\"fr\"}");
        Assert.Equal("permission_denied", result.Error!.Code);
        var list = await runtime.Commands.ExecuteJsonAsync("project.list", "{}");
        Assert.Empty(list.Data!.Value.EnumerateArray());
    }

    [Fact]
    public async Task ApprovedRequestCannotBeReplayed()
    {
        var runtime = Runtime();
        var calls = 0;
        await using var server = AgentIpcServer.Start(runtime, (_, _, _) => { calls++; return Task.FromResult(true); });
        const string input = "{\"name\":\"Once\",\"sourceLang\":\"en\",\"targetLang\":\"fr\"}";
        var id = Guid.NewGuid().ToString("N");
        Assert.Null(await Raw(server, id, input));
        Assert.Equal("replay_rejected", await Raw(server, id.ToUpperInvariant(), input));
        Assert.Equal(1, calls);
        var list = await runtime.Commands.ExecuteJsonAsync("project.list", "{}");
        Assert.Single(list.Data!.Value.EnumerateArray());
    }

    [Fact]
    public async Task MalformedFrameIsRejectedAndServerRemainsAvailable()
    {
        var runtime = Runtime();
        var calls = 0;
        await using var server = AgentIpcServer.Start(runtime, (_, _, _) => { calls++; return Task.FromResult(true); });
        using (var pipe = new NamedPipeClientStream(".", server.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await pipe.ConnectAsync(timeout.Token);
            var header = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(header, 1024 * 1024 + 1);
            await pipe.WriteAsync(header, timeout.Token);
        }
        var result = await AgentIpcClient.ExecuteAsync(server.PipeName, server.Capability, "project.list", "{}");
        Assert.True(result.Success);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task DisconnectedClientCannotUseLateApprovalEvenWhenCallbackIgnoresCancellation()
    {
        var runtime = Runtime();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var approval = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = AgentIpcServer.Start(runtime, (_, _, token) =>
        {
            token.Register(() => cancelled.TrySetResult());
            entered.TrySetResult();
            return approval.Task;
        });
        using (var pipe = new NamedPipeClientStream(".", server.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await pipe.ConnectAsync(timeout.Token);
            await SendRequest(pipe, server, Guid.NewGuid().ToString("N"), "project.create",
                "{\"name\":\"Never\",\"sourceLang\":\"en\",\"targetLang\":\"fr\"}", timeout.Token);
            await entered.Task.WaitAsync(timeout.Token);
        }
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        approval.SetResult(true);
        var list = await AgentIpcClient.ExecuteAsync(server.PipeName, server.Capability, "project.list", "{}");
        Assert.True(list.Success);
        Assert.Empty(list.Data!.Value.EnumerateArray());
    }

    [Fact]
    public async Task ApprovedWriteRequiresFreshClientChallengeResponse()
    {
        var runtime = Runtime();
        await using var server = AgentIpcServer.Start(runtime, (_, _, _) => Task.FromResult(true));
        using (var pipe = new NamedPipeClientStream(".", server.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await pipe.ConnectAsync(timeout.Token);
            await SendRequest(pipe, server, Guid.NewGuid().ToString("N"), "project.create",
                "{\"name\":\"Never\",\"sourceLang\":\"en\",\"targetLang\":\"fr\"}", timeout.Token);
            using var challenge = await ReadResponse(pipe, timeout.Token);
            Assert.Equal(JsonValueKind.String, challenge.RootElement.GetProperty("challenge").ValueKind);
            await pipe.WriteAsync(new byte[32], timeout.Token);
        }
        var list = await AgentIpcClient.ExecuteAsync(server.PipeName, server.Capability, "project.list", "{}");
        Assert.True(list.Success);
        Assert.Empty(list.Data!.Value.EnumerateArray());
    }

    [Fact]
    public async Task InvalidPermissionAndRequestFailureDoNotStopServer()
    {
        var runtime = Runtime();
        var invalid = new TestCommand("test.invalid", (CommandPermission)42, false);
        var failing = new TestCommand("test.failure", CommandPermission.Read, true);
        runtime.Commands.Register(invalid);
        runtime.Commands.Register(failing);
        var approvals = 0;
        await using var server = AgentIpcServer.Start(runtime, (_, _, _) => { approvals++; return Task.FromResult(true); });
        var denied = await AgentIpcClient.ExecuteAsync(server.PipeName, server.Capability, invalid.Name, "{}");
        Assert.Equal("permission_denied", denied.Error!.Code);
        Assert.Equal(0, invalid.Executions);
        Assert.Equal(0, approvals);
        await Assert.ThrowsAnyAsync<Exception>(() => AgentIpcClient.ExecuteAsync(server.PipeName, server.Capability, failing.Name, "{}"));
        var read = await AgentIpcClient.ExecuteAsync(server.PipeName, server.Capability, "project.list", "{}");
        Assert.True(read.Success);
    }

    [Fact]
    public async Task ClientCancellationCancelsApprovalAndPreventsWrite()
    {
        var runtime = Runtime();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = AgentIpcServer.Start(runtime, async (_, _, token) =>
        {
            entered.SetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { cancelled.TrySetResult(); }
            return true;
        });
        using var stop = new CancellationTokenSource();
        var request = AgentIpcClient.ExecuteAsync(server.PipeName, server.Capability, "project.create", "{}", stop.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var list = await runtime.Commands.ExecuteJsonAsync("project.list", "{}");
        Assert.Empty(list.Data!.Value.EnumerateArray());
    }

    [Fact]
    public async Task CliUsesBridgeAndNeverFallsBackToLocalDatabase()
    {
        var runtime = Runtime();
        await using var server = AgentIpcServer.Start(runtime, (_, _, _) => Task.FromResult(false));
        var offline = Path.Combine(_directory, "offline.db");
        var bridged = await RunCli(server.PipeName, server.Capability, offline);
        Assert.Equal(0, bridged.ExitCode);
        Assert.False(File.Exists(offline));
        var incomplete = await RunCli(server.PipeName, null, offline);
        Assert.NotEqual(0, incomplete.ExitCode);
        Assert.Contains("bridge_unavailable", incomplete.Output);
        Assert.False(File.Exists(offline));
        var failed = await RunCli("missing-" + Guid.NewGuid().ToString("N"), server.Capability, offline);
        Assert.NotEqual(0, failed.ExitCode);
        Assert.Contains("bridge_unavailable", failed.Output);
        Assert.False(File.Exists(offline));
    }

    private static async Task<string?> Raw(AgentIpcServer server, string id, string input)
    {
        using var pipe = new NamedPipeClientStream(".", server.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await pipe.ConnectAsync(timeout.Token);
        await SendRequest(pipe, server, id, "project.create", input, timeout.Token);
        using var first = await ReadResponse(pipe, timeout.Token);
        JsonDocument? final = null;
        if (first.RootElement.GetProperty("challenge").ValueKind == JsonValueKind.String)
        {
            await pipe.WriteAsync(Convert.FromHexString(first.RootElement.GetProperty("challenge").GetString()!), timeout.Token);
            final = await ReadResponse(pipe, timeout.Token);
        }
        using (final)
        {
            var error = (final ?? first).RootElement.GetProperty("result").GetProperty("error");
            return error.ValueKind == JsonValueKind.Null ? null : error.GetProperty("code").GetString();
        }
    }

    private static async Task SendRequest(Stream pipe, AgentIpcServer server, string id, string command, string input, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 2, id, capability = server.Capability, command, input });
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, bytes.Length);
        await pipe.WriteAsync(header, token);
        await pipe.WriteAsync(bytes, token);
    }

    private static async Task<JsonDocument> ReadResponse(Stream pipe, CancellationToken token)
    {
        var header = new byte[4];
        await pipe.ReadExactlyAsync(header, token);
        var bytes = new byte[BinaryPrimitives.ReadInt32BigEndian(header)];
        await pipe.ReadExactlyAsync(bytes, token);
        return JsonDocument.Parse(bytes);
    }

    public sealed class TestInput { }
    public sealed class CyclicOutput { public CyclicOutput? Next { get; set; } }
    private sealed class TestCommand(string name, CommandPermission permission, bool cyclic) : ICommand<TestInput, CyclicOutput>
    {
        public string Name => name;
        public string Description => "test";
        public CommandPermission Permission => permission;
        public int Executions { get; private set; }
        public Task<CyclicOutput> ExecuteAsync(TestInput input, CancellationToken cancellationToken = default)
        {
            Executions++;
            var output = new CyclicOutput();
            if (cyclic) output.Next = output;
            return Task.FromResult(output);
        }
    }

    private static async Task<(int ExitCode, string Output)> RunCli(string pipe, string? capability, string db)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(typeof(PawlyCAT.Cli.CliApplication).Assembly.Location);
        foreach (var arg in new[] { "agent", "tool", "project.list", "--db", db }) start.ArgumentList.Add(arg);
        start.Environment[AgentIpcServer.PipeEnvironmentVariable] = pipe;
        if (capability is null) start.Environment.Remove(AgentIpcServer.CapabilityEnvironmentVariable);
        else start.Environment[AgentIpcServer.CapabilityEnvironmentVariable] = capability;
        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        return (process.ExitCode, output);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
