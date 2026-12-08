using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Schema;
using Microsoft.Data.Sqlite;
using PawlyCAT.Core.Segments;

namespace PawlyCAT.Core.Commands;

public sealed class CommandRegistry : ICommandDispatcher
{
    private readonly ConcurrentDictionary<string, Registration> _commands = new(StringComparer.Ordinal);
    private readonly JsonSerializerOptions _json = CommandJson.CreateOptions();

    // Agent CLI and IPC use this list to discover commands before checking permissions.
    public IReadOnlyList<CommandMetadata> Commands => RegisteredCommands
        .Where(command => !SegmentCommandNames.IsDesktopOnly(command.Name)).ToArray();

    private IEnumerable<CommandMetadata> RegisteredCommands => _commands.Values
        .Select(command => command.Metadata).OrderBy(command => command.Name, StringComparer.Ordinal);

    public void Register<TInput, TOutput>(ICommand<TInput, TOutput> command) where TInput : class
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.Name);
        var registration = new Registration(
            new(command.Name, command.Description, command.Permission, typeof(TInput), typeof(TOutput)),
            async (input, token) => await command.ExecuteAsync((TInput)input, token).ConfigureAwait(false));
        if (!_commands.TryAdd(command.Name, registration))
            throw new InvalidOperationException($"Command '{command.Name}' is already registered.");
    }

    public IReadOnlyList<CommandDefinition> ExportDefinitions() => ExportDefinitions(RegisteredCommands);

    internal IReadOnlyList<CommandDefinition> ExportAgentDefinitions() => ExportDefinitions(Commands);

    private CommandDefinition[] ExportDefinitions(IEnumerable<CommandMetadata> commands) =>
        commands.Select(metadata => new CommandDefinition(
            metadata.Name, metadata.Description, metadata.Permission,
            _json.GetJsonSchemaAsNode(metadata.InputType), _json.GetJsonSchemaAsNode(metadata.OutputType))).ToArray();

    public async Task<CommandResult<TOutput>> ExecuteAsync<TInput, TOutput>(
        string name, TInput input, CancellationToken cancellationToken = default) where TInput : class
    {
        if (!_commands.TryGetValue(name, out var command))
            return CommandResult<TOutput>.Fail("command_not_found", $"Unknown command '{name}'.");
        if (command.Metadata.InputType != typeof(TInput) || command.Metadata.OutputType != typeof(TOutput))
            return CommandResult<TOutput>.Fail("type_mismatch", "The input or output type does not match the command contract.");
        if (input is null)
            return CommandResult<TOutput>.Fail("validation_error", "Command input is required.");
        var result = await InvokeAsync(command, input, cancellationToken).ConfigureAwait(false);
        return result.Success
            ? CommandResult<TOutput>.Ok((TOutput)result.Data!)
            : CommandResult<TOutput>.Fail(result.Error!.Code, result.Error.Message);
    }

    public async Task<CommandResult<JsonElement?>> ExecuteJsonAsync(
        string name, string inputJson, CancellationToken cancellationToken = default)
    {
        if (!_commands.TryGetValue(name, out var command))
            return CommandResult<JsonElement?>.Fail("command_not_found", $"Unknown command '{name}'.");
        object? input;
        try
        {
            input = JsonSerializer.Deserialize(inputJson, command.Metadata.InputType, _json);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentNullException)
        {
            return CommandResult<JsonElement?>.Fail("validation_error", "Input must be a JSON object matching the command contract.");
        }
        if (input is null)
            return CommandResult<JsonElement?>.Fail("validation_error", "Command input is required.");
        var result = await InvokeAsync(command, input, cancellationToken).ConfigureAwait(false);
        return result.Success
            ? CommandResult<JsonElement?>.Ok(JsonSerializer.SerializeToElement(result.Data, command.Metadata.OutputType, _json))
            : CommandResult<JsonElement?>.Fail(result.Error!.Code, result.Error.Message);
    }

    private static async Task<CommandResult<object>> InvokeAsync(
        Registration command, object input, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return CommandResult<object>.Ok((await command.Execute(input, cancellationToken).ConfigureAwait(false))!);
        }
        catch (CommandException exception)
        {
            return CommandResult<object>.Fail(exception.Code, exception.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return CommandResult<object>.Fail("cancelled", "The command was cancelled.");
        }
        catch (SqliteException)
        {
            return CommandResult<object>.Fail("storage_error", "The database operation failed.");
        }
        catch (FileNotFoundException)
        {
            return CommandResult<object>.Fail("file_not_found", "The input file was not found.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return CommandResult<object>.Fail("file_error", "The file operation failed. Check the path and file permissions.");
        }
        catch (Exception)
        {
            return CommandResult<object>.Fail("internal_error", "The command could not be completed.");
        }
    }

    private sealed record Registration(
        CommandMetadata Metadata, Func<object, CancellationToken, Task<object?>> Execute);
}
