using System.Text;
using PawlyCAT.Core;
using PawlyCAT.Core.Projects;

namespace PawlyCAT.Tests;

internal sealed class DocumentTestWorkspace : IDisposable
{
    public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "PawlyCAT.Tests", Guid.NewGuid().ToString("N"));
    public string DatabasePath => Path.Combine(DirectoryPath, "pawlycat.db");
    public PawlyCATRuntime Runtime { get; }

    public DocumentTestWorkspace() => Runtime = new PawlyCATRuntime(DatabasePath);
    public string PathFor(string name) => Path.Combine(DirectoryPath, name);
    public async Task<string> WriteTxt(string text, bool bom = false, string name = "source.txt")
    {
        var path = PathFor(name);
        await File.WriteAllTextAsync(path, text, new UTF8Encoding(bom));
        return path;
    }
    public Task<ProjectDto> CreateProject() => Execute<CreateProjectInput, ProjectDto>(
        "project.create", new("TXT project", "en", "zh"));
    public async Task<TOutput> Execute<TInput, TOutput>(string name, TInput input) where TInput : class
    {
        var result = await Runtime.Commands.ExecuteAsync<TInput, TOutput>(name, input);
        Assert.True(result.Success, $"{result.Error?.Code}: {result.Error?.Message}");
        return result.Data!;
    }
    public void Dispose() => Directory.Delete(DirectoryPath, recursive: true);
}
