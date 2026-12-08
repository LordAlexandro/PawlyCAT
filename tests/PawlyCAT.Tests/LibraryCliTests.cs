using System.Text.Json;
using PawlyCAT.Cli;

namespace PawlyCAT.Tests;

public sealed class LibraryCliTests : IDisposable
{
    private readonly DocumentTestWorkspace _workspace = new();

    [Theory]
    [InlineData("tm")]
    [InlineData("tb")]
    public async Task LibraryCommandsSupportJsonAndHumanOutputAndPackages(string kind)
    {
        var created = await Json(kind, "library", "create", "--name", "CLI library", "--source", "en", "--target", "zh", "--desc", "metadata");
        var id = created.GetProperty("id").GetString()!;
        var listed = await Json(kind, "library", "list", "--query", "CLI");
        Assert.Equal(id, Assert.Single(listed.EnumerateArray()).GetProperty("id").GetString());
        if (kind == "tm")
            await Json("tm", "add", "--source", "en", "--target", "zh", "--src-text", "cat", "--tgt-text", "猫", "--library", id);
        else
            await Json("tb", "upsert", "--source", "en", "--target", "zh", "--src-term", "cat", "--tgt-term", "猫", "--library", id, "--case-sensitive");
        Assert.Single((await Json(kind, "list", "--library", id)).EnumerateArray());
        var renamed = await Json(kind, "library", "update", id, "--name", "renamed", "--desc", "new description");
        Assert.Equal("renamed", renamed.GetProperty("name").GetString());
        var path = _workspace.PathFor($"CLI package.pawly{kind}.json");
        var exported = await Json(kind, "library", "export", id, "--out", path);
        Assert.Equal(1, exported.GetProperty("entryCount").GetInt32());
        Assert.True(File.Exists(path));
        var imported = await Json(kind, "library", "import", "--file", path, "--name", "copy");
        var copyId = imported.GetProperty("library").GetProperty("id").GetString()!;
        Assert.NotEqual(id, copyId);
        Assert.Equal(1, imported.GetProperty("importedCount").GetInt32());
        var humanList = await Run(kind, "library", "list");
        Assert.Equal(0, humanList.Code);
        Assert.Empty(humanList.Error);
        Assert.Contains("renamed", humanList.Output);
        Assert.Contains("copy", humanList.Output);
        await Json(kind, "library", "delete", id);
        Assert.Empty((await Json(kind, "list", "--library", id)).EnumerateArray());
        var missing = await Run(kind, "library", "delete", id, "--json");
        Assert.Equal(1, missing.Code);
        Assert.Contains("not_found", missing.Error);
        var invalid = await Run(kind, "library", "create", "--json");
        Assert.Equal(2, invalid.Code);
        Assert.Contains("usage_error", invalid.Error);
    }

    [Fact]
    public async Task ProjectSettingsCommandsPersistExactMountListsAndFilterSearches()
    {
        var tm = await Json("tm", "library", "create", "--name", "CLI TM");
        var tb = await Json("tb", "library", "create", "--name", "CLI TB");
        var tmId = tm.GetProperty("id").GetString()!;
        var tbId = tb.GetProperty("id").GetString()!;
        var project = await Json("project", "create", "--name", "empty", "--source", "en", "--target", "zh", "--tm-mounts", "[]", "--tb-mounts", "[]");
        var projectId = project.GetProperty("id").GetString()!;
        var settings = await Json("project", "settings", "get", projectId);
        Assert.Empty(settings.GetProperty("tmMounts").EnumerateArray());
        Assert.Empty(settings.GetProperty("tbMounts").EnumerateArray());
        var tmMounts = JsonSerializer.Serialize(new[] { new { libraryId = tmId, isEnabled = true, syncOnConfirm = false, priority = 3 } });
        var tbMounts = JsonSerializer.Serialize(new[] { new { libraryId = tbId, isEnabled = true, autoSync = false, priority = 4 } });
        var changed = await Json("project", "settings", "update", projectId, "--name", "changed", "--desc", "settings", "--tm-mounts", tmMounts, "--tb-mounts", tbMounts);
        Assert.Equal("changed", changed.GetProperty("project").GetProperty("name").GetString());
        Assert.False(Assert.Single(changed.GetProperty("tmMounts").EnumerateArray()).GetProperty("syncOnConfirm").GetBoolean());
        Assert.False(Assert.Single(changed.GetProperty("tbMounts").EnumerateArray()).GetProperty("autoSync").GetBoolean());
        var human = await Run("project", "settings", "get", "--project", projectId);
        Assert.Equal(0, human.Code);
        Assert.Contains(tmId, human.Output);
        await Json("tm", "add", "--source", "en", "--target", "zh", "--src-text", "cat", "--tgt-text", "猫", "--library", tmId);
        await Json("tb", "upsert", "--source", "en", "--target", "zh", "--src-term", "cat", "--tgt-term", "猫", "--library", tbId);
        foreach (var kind in new[] { "tm", "tb" })
        {
            var verb = kind == "tm" ? "search" : "match";
            var result = await Json(kind, verb, "--text", "cat", "--source", "en", "--target", "zh", "--project", projectId);
            Assert.Single(result.EnumerateArray());
            var empty = await Json(kind, verb, "--text", "cat", "--source", "en", "--target", "zh", "--project", projectId, "--libraries", "[]");
            Assert.Empty(empty.EnumerateArray());
        }
        var invalidJson = await Run("project", "settings", "update", projectId, "--name", "bad", "--tm-mounts", "{", "--tb-mounts", "[]", "--json");
        Assert.Equal(2, invalidJson.Code);
        Assert.Contains("usage_error", invalidJson.Error);
        var nullJson = await Run("project", "settings", "update", projectId, "--name", "bad", "--tm-mounts", "null", "--tb-mounts", "[]", "--json");
        Assert.Equal(2, nullJson.Code);
        var unchanged = await Json("project", "settings", "get", projectId);
        Assert.Equal("changed", unchanged.GetProperty("project").GetProperty("name").GetString());
    }

    private async Task<JsonElement> Json(params string[] arguments)
    {
        var result = await Run([.. arguments, "--json"]);
        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        using var json = JsonDocument.Parse(result.Output);
        return json.RootElement.GetProperty("data").Clone();
    }
    private async Task<(int Code, string Output, string Error)> Run(params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await CliApplication.RunAsync([.. arguments, "--db", _workspace.DatabasePath], output, error);
        return (code, output.ToString(), error.ToString());
    }
    public void Dispose() => _workspace.Dispose();
}
