using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace PawlyCAT.Core.Commands;

[JsonConverter(typeof(JsonStringEnumConverter<CommandPermission>))]
public enum CommandPermission { Read, Write }

public sealed record CommandError(string Code, string Message);

public sealed record CommandResult<T>(bool Success, T? Data, CommandError? Error)
{
    public static CommandResult<T> Ok(T data) => new(true, data, null);
    public static CommandResult<T> Fail(string code, string message) => new(false, default, new(code, message));
}

public sealed record CommandMetadata(
    string Name, string Description, CommandPermission Permission, Type InputType, Type OutputType);

public sealed record CommandDefinition(
    string Name, string Description, CommandPermission Permission, JsonNode InputSchema, JsonNode OutputSchema);

public interface ICommand<TInput, TOutput> where TInput : class
{
    string Name { get; }
    string Description { get; }
    CommandPermission Permission { get; }
    Task<TOutput> ExecuteAsync(TInput input, CancellationToken cancellationToken = default);
}

public interface ICommandDispatcher
{
    Task<CommandResult<TOutput>> ExecuteAsync<TInput, TOutput>(
        string name, TInput input, CancellationToken cancellationToken = default) where TInput : class;
    Task<CommandResult<JsonElement?>> ExecuteJsonAsync(
        string name, string inputJson, CancellationToken cancellationToken = default);
}

public sealed class CommandException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public static class CommandJson
{
    // A fresh instance prevents callers from changing the registry's serialization policy.
    public static JsonSerializerOptions CreateOptions() => new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };
}
