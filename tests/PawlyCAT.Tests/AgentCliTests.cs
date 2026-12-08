using System.Globalization;
using System.Text.Json;
using PawlyCAT.Cli;

namespace PawlyCAT.Tests;

public sealed class AgentCliTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PawlyCAT.Tests", Guid.NewGuid().ToString("N"));
    private string DatabasePath => Path.Combine(_directory, "agent.db");

    [Fact]
    public async Task ToolInvokesReadCommandWithStableJson()
    {
        var result = await Run("agent", "tool", "project.list");

        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        using var json = JsonDocument.Parse(result.Output);
        Assert.True(json.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal(JsonValueKind.Array, json.RootElement.GetProperty("data").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("error").ValueKind);
    }

    [Fact]
    public async Task ToolRejectsWriteCommandsAndUnknownCommands()
    {
        var write = await Run("agent", "tool", "project.create", "--input", "{}");
        Assert.Equal(1, write.Code);
        Assert.Equal("permission_denied", ErrorCode(write.Output));

        var unknown = await Run("agent", "tool", "project.not-real");
        Assert.Equal(1, unknown.Code);
        Assert.Equal("command_not_found", ErrorCode(unknown.Output));
    }

    [Fact]
    public async Task ToolPassesInputJsonToReadCommand()
    {
        var result = await Run("agent", "tool", "project.settings.get", "--input", "{\"projectId\":\"missing\"}");

        Assert.Equal(1, result.Code);
        Assert.Equal("project_not_found", ErrorCode(result.Output));
    }

    [Fact]
    public async Task HealthReturnsJsonAndUsesProvidedDatabase()
    {
        var result = await Run("agent", "health");

        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        Assert.Equal("{\"status\":\"ok\"}", result.Output.Trim());
        Assert.True(File.Exists(DatabasePath));
    }

    [Theory]
    [InlineData("agent", "tool")]
    [InlineData("agent", "tool", "project.list", "--nope", "x")]
    [InlineData("agent", "tool", "project.list", "--input", "{}", "--input", "{}")]
    [InlineData("agent", "health", "--input", "{}")]
    public async Task InvalidAgentUsageReturnsJson(params string[] args)
    {
        var result = await Run(args);

        Assert.Equal(2, result.Code);
        Assert.Equal("usage_error", ErrorCode(result.Output));
        Assert.Empty(result.Error);
    }

    private async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        Directory.CreateDirectory(_directory);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var fullArgs = args.Contains("--db", StringComparer.Ordinal) ? args : [.. args, "--db", DatabasePath];
        var code = await CliApplication.RunAsync(fullArgs, output, error);
        return (code, output.ToString(), error.ToString());
    }

    private static string? ErrorCode(string output) =>
        JsonDocument.Parse(output).RootElement.GetProperty("error").GetProperty("code").GetString();

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
