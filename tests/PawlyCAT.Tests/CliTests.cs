using System.Globalization;
using System.Text.Json;
using PawlyCAT.Cli;

namespace PawlyCAT.Tests;

public sealed class CliTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PawlyCAT.Tests", Guid.NewGuid().ToString("N"));
    private string DatabasePath => Path.Combine(_directory, "cli.db");

    [Fact]
    public async Task JsonCommandsSupportFullLifecycleAndErrorsUseStderr()
    {
        var created = await Run("project", "create", "--name", "中文项目", "--source", "en", "--target", "zh-CN",
            "--desc", "CLI description", "--json");
        Assert.Equal(0, created.Code);
        Assert.Empty(created.Error);
        var data = JsonDocument.Parse(created.Output).RootElement.GetProperty("data");
        Assert.Equal("中文项目", data.GetProperty("name").GetString());
        var id = data.GetProperty("id").GetString()!;
        Assert.Equal("CLI description", data.GetProperty("description").GetString());

        var list = await Run("project", "list", "--json");
        Assert.Equal(0, list.Code);
        Assert.Single(JsonDocument.Parse(list.Output).RootElement.GetProperty("data").EnumerateArray());
        var opened = await Run("project", "open", id, "--json");
        Assert.Equal(0, opened.Code);
        Assert.NotEqual(JsonValueKind.Null, JsonDocument.Parse(opened.Output).RootElement.GetProperty("data").GetProperty("lastOpenedAt").ValueKind);
        Assert.Equal(0, (await Run("project", "delete", id, "--json")).Code);

        var missing = await Run("project", "open", id, "--json");
        Assert.Equal(1, missing.Code);
        Assert.Empty(missing.Output);
        var failure = JsonDocument.Parse(missing.Error).RootElement;
        Assert.False(failure.GetProperty("success").GetBoolean());
        Assert.Equal("project_not_found", failure.GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("project", "create", "--name", "Missing languages")]
    [InlineData("project", "list", "--unknown")]
    [InlineData("project", "list", "unexpected")]
    [InlineData("project", "list", "--name", "unsupported")]
    [InlineData("project", "open")]
    [InlineData("project", "delete", "id", "extra")]
    [InlineData("project", "list", "--json", "--json")]
    [InlineData("project", "list", "--db")]
    public async Task InvalidUsageReturnsTwoWithoutCreatingDatabase(params string[] args)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(2, await CliApplication.RunAsync(args, output, error));
        Assert.Empty(output.ToString());
        Assert.Contains("usage_error", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task JsonUsageErrorsUseJsonOnStderr()
    {
        var result = await Run("project", "create", "--json");
        Assert.Equal(2, result.Code);
        Assert.Empty(result.Output);
        Assert.Equal("usage_error", JsonDocument.Parse(result.Error).RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public async Task HumanOutputAndValidationFailureUseAppropriateStreams()
    {
        var empty = await Run("project", "list");
        Assert.Equal(0, empty.Code);
        Assert.Contains("No projects.", empty.Output, StringComparison.Ordinal);
        Assert.Empty(empty.Error);
        var failure = await Run("project", "create", "--name", " ", "--source", "en", "--target", "zh");
        Assert.Equal(1, failure.Code);
        Assert.Empty(failure.Output);
        Assert.Contains("validation_error", failure.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidDatabaseLocationReturnsRuntimeError()
    {
        Directory.CreateDirectory(_directory);
        var result = await Run("project", "list", "--json", "--db", _directory);
        Assert.Equal(1, result.Code);
        Assert.Empty(result.Output);
        Assert.Equal("runtime_error", JsonDocument.Parse(result.Error).RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    private async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var fullArgs = args.Contains("--db", StringComparer.Ordinal) ? args : [.. args, "--db", DatabasePath];
        var code = await CliApplication.RunAsync(fullArgs, output, error);
        return (code, output.ToString(), error.ToString());
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
