using System.Globalization;
using System.Text.Json;
using PawlyCAT.Cli;
using PawlyCAT.Core;

namespace PawlyCAT.Tests;

public sealed class TranslationMemoryCliTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PawlyCAT.Tests", Guid.NewGuid().ToString("N"));
    private readonly string _databasePath;
    private readonly string _tmDatabasePath;

    public TranslationMemoryCliTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "pawlycat.db");
        _tmDatabasePath = Path.Combine(_directory, "tm-custom.db");
    }

    [Fact]
    public async Task CliTmCommandsUseCustomDatabaseAndCompleteLifecycle()
    {
        var added = await RunJson("tm", "add", "--source", "en", "--target", "zh", "--src-text", "Hello", "--tgt-text", "你好");
        var id = added.GetProperty("id").GetString()!;
        Assert.Equal(1, added.GetProperty("usageCount").GetInt64());
        var searched = await RunJson("tm", "search", "--text", "hello", "--source", "en", "--target", "zh");
        Assert.Equal(99, searched[0].GetProperty("matchPercent").GetInt32());
        Assert.Equal("你好", searched[0].GetProperty("entry").GetProperty("targetText").GetString());
        var listed = await RunJson("tm", "list", "--source", "en", "--target", "zh", "--query", "hell");
        Assert.Single(listed.EnumerateArray());
        var deleted = await RunJson("tm", "delete", id);
        Assert.Equal(id, deleted.GetProperty("id").GetString());
        Assert.Empty((await RunJson("tm", "list")).EnumerateArray());
        Assert.True(File.Exists(_tmDatabasePath));
        Assert.False(File.Exists(_databasePath) && new PawlyCATRuntime(_databasePath, _tmDatabasePath).TmDatabasePath == _databasePath);
    }

    [Theory]
    [InlineData("tm", "search", "--text", "text", "--source", "en")]
    [InlineData("tm", "search", "--text", "text", "--source", "en", "--target", "zh", "--min", "101")]
    [InlineData("tm", "search", "--text", "text", "--source", "en", "--target", "zh", "--limit", "0")]
    [InlineData("tm", "list", "--limit", "0")]
    [InlineData("tm", "add", "--source", "en", "--target", "zh", "--src-text", "text")]
    [InlineData("tm", "delete")]
    [InlineData("tm", "add", "--source", "en", "--target", "zh", "--src-text", "text", "--tgt-text", "target", "--tm-db", "--bad")]
    public async Task InvalidTmUsageReturnsJsonErrorOnStderr(params string[] arguments)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await CliApplication.RunAsync([.. arguments, "--db", _databasePath, "--tm-db", _tmDatabasePath, "--json"], output, error);
        Assert.Equal(2, code);
        Assert.Empty(output.ToString());
        Assert.Equal("usage_error", JsonDocument.Parse(error.ToString()).RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task HumanTmOutputUsesStdoutAndMissingEntryUsesStderr()
    {
        var empty = await Run("tm", "list");
        Assert.Equal(0, empty.Code);
        Assert.Contains("No TM entries.", empty.Output, StringComparison.Ordinal);
        var missing = await Run("tm", "delete", "missing");
        Assert.Equal(1, missing.Code);
        Assert.Empty(missing.Output);
        Assert.Contains("tm_entry_not_found", missing.Error, StringComparison.Ordinal);
    }

    private async Task<JsonElement> RunJson(params string[] arguments)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await CliApplication.RunAsync([.. arguments, "--db", _databasePath, "--tm-db", _tmDatabasePath, "--json"], output, error);
        Assert.Equal(0, code);
        Assert.Empty(error.ToString());
        using var json = JsonDocument.Parse(output.ToString());
        Assert.True(json.RootElement.GetProperty("success").GetBoolean());
        return json.RootElement.GetProperty("data").Clone();
    }

    private async Task<(int Code, string Output, string Error)> Run(params string[] arguments)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await CliApplication.RunAsync([.. arguments, "--db", _databasePath, "--tm-db", _tmDatabasePath], output, error);
        return (code, output.ToString(), error.ToString());
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
