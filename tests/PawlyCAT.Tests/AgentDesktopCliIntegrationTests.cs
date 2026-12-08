using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PawlyCAT.Core;
using PawlyCAT.Core.Ipc;
using PawlyCAT.Core.Projects;

namespace PawlyCAT.Tests;

public sealed class AgentDesktopCliIntegrationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PawlyCAT.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task CliProcessUsesHostDatabaseAndPublishesWriteEvent()
    {
        var runtime = new PawlyCATRuntime(Path.Combine(_directory, "host.db"));
        var events = new List<ProjectCreatedEvent>();
        using var subscription = runtime.Events.Subscribe<ProjectCreatedEvent>(events.Add);
        string? approvedCommand = null, approvedInput = null;
        await using var server = AgentIpcServer.Start(runtime, (command, input, _) =>
        {
            approvedCommand = command;
            approvedInput = input;
            return Task.FromResult(true);
        });
        var offline = Path.Combine(_directory, "must-not-exist.db");
        const string input = "{\"name\":\"Unicode 測試\",\"sourceLang\":\"en\",\"targetLang\":\"fr\"}";
        var created = await RunCli(server.PipeName, server.Capability, "project.create", input, offline);
        Assert.Equal(0, created.ExitCode);
        Assert.Empty(created.Error);
        using var createdJson = JsonDocument.Parse(created.Output);
        Assert.True(createdJson.RootElement.GetProperty("success").GetBoolean());
        var project = createdJson.RootElement.GetProperty("data");
        Assert.Equal("Unicode 測試", project.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, createdJson.RootElement.GetProperty("error").ValueKind);
        Assert.Equal("project.create", approvedCommand);
        Assert.Equal(input, approvedInput);
        Assert.Single(events);
        Assert.Equal(project.GetProperty("id").GetString(), events[0].Project.Id);
        var list = await RunCli(server.PipeName, server.Capability, "project.list", "{}", offline);
        Assert.Equal(0, list.ExitCode);
        Assert.Empty(list.Error);
        using var listJson = JsonDocument.Parse(list.Output);
        Assert.Equal(project.GetProperty("id").GetString(), listJson.RootElement.GetProperty("data")[0].GetProperty("id").GetString());
        Assert.False(File.Exists(offline));
    }

    [Fact]
    public async Task CliProcessReportsAuthenticationDenialValidationAndUsageAsJson()
    {
        var runtime = new PawlyCATRuntime(Path.Combine(_directory, "host.db"));
        var approvals = 0;
        await using var server = AgentIpcServer.Start(runtime, (_, _, _) => { approvals++; return Task.FromResult(false); });
        var offline = Path.Combine(_directory, "must-not-exist.db");
        const string input = "{\"name\":\"No\",\"sourceLang\":\"en\",\"targetLang\":\"fr\"}";
        AssertError(await RunCli(server.PipeName, new string('0', 64), "project.create", input, offline), 1, "unauthorized");
        Assert.Equal(0, approvals);
        AssertError(await RunCli(server.PipeName, server.Capability, "project.create", input, offline), 1, "permission_denied");
        Assert.Equal(1, approvals);
        AssertError(await RunCli(server.PipeName, server.Capability, "project.create", "{", offline), 1, "validation_error");
        AssertError(await RunCli(server.PipeName, server.Capability, "project.list", "[]", offline), 1, "validation_error");
        AssertError(await RunCli(server.PipeName, server.Capability, "project.unknown", "{}", offline), 1, "command_not_found");
        AssertError(await RunCli(server.PipeName, null, "project.list", "{}", offline), 1, "bridge_unavailable");
        AssertError(await RunCli(server.PipeName, server.Capability, "--invalid", "{}", offline), 2, "usage_error");
        Assert.Equal(1, approvals);
        Assert.False(File.Exists(offline));
        var list = await runtime.Commands.ExecuteJsonAsync("project.list", "{}");
        Assert.Empty(list.Data!.Value.EnumerateArray());
    }

    private static void AssertError((int ExitCode, string Output, string Error) result, int code, string error)
    {
        Assert.Equal(code, result.ExitCode);
        Assert.Empty(result.Error);
        using var json = JsonDocument.Parse(result.Output);
        Assert.False(json.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("data").ValueKind);
        Assert.Equal(error, json.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("error").GetProperty("message").GetString()));
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunCli(string pipe, string? capability, string command, string input, string db)
    {
        var desktop = Environment.GetEnvironmentVariable("PAWLYCAT_TEST_DESKTOP_EXE");
        var start = new ProcessStartInfo(desktop ?? "dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        if (desktop is null) start.ArgumentList.Add(typeof(PawlyCAT.Cli.CliApplication).Assembly.Location);
        else start.ArgumentList.Add("--cli");
        foreach (var arg in new[] { "agent", "tool", command, "--input", input, "--db", db }) start.ArgumentList.Add(arg);
        start.Environment[AgentIpcServer.PipeEnvironmentVariable] = pipe;
        if (capability is null) start.Environment.Remove(AgentIpcServer.CapabilityEnvironmentVariable);
        else start.Environment[AgentIpcServer.CapabilityEnvironmentVariable] = capability;
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        return (process.ExitCode, await stdout, await stderr);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
